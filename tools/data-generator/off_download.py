"""
Stage 1: download products from Open Food Facts into a small local Parquet file.

Source is the official OFF Parquet export on Hugging Face (rebuilt daily from the JSONL dump).
The whole file has millions of products, so we keep only the products sold in the selected
countries (and drop editor/audit columns).

Usage:
    # downloads food.parquet to data/off/ (resumable, reused when unchanged), then filters it
    python off_download.py

    # optional: HF_TOKEN in .env avoids anonymous rate limits on Hugging Face

    # only print the source schema (useful when OFF changes the export)
    python off_download.py --describe

Data licence: Open Database License (ODbL) - the app must credit Open Food Facts.
"""

import argparse
import os
import time
from pathlib import Path

import duckdb
import httpx
from dotenv import load_dotenv

load_dotenv()

OFF_PARQUET_URL = (
    "https://huggingface.co/datasets/openfoodfacts/product-database/resolve/main/food.parquet"
)
DEFAULT_OUTPUT = Path("data/off/off_products.parquet")
DEFAULT_CACHE = Path("data/off/food.parquet")
DEFAULT_COUNTRIES = ["en:czech-republic"]

# The filtered file is small, so we keep almost everything and let off_convert.py
# decide what to use. Only editor/audit metadata that Pinula never needs is dropped.
EXCLUDED_COLUMNS = {
    "checkers_tags", "correctors_tags", "editors", "informers_tags", "photographers",
    "creator", "last_editor", "last_modified_by", "owner", "owner_fields",
    "entry_dates_tags", "last_edit_dates_tags", "link", "cities_tags",
    "emb_codes", "emb_codes_tags", "data_sources_tags", "misc_tags",
    "packaging_text", "environmental_score_data", "compared_to_category",
}


def download_file(url: str, target: Path) -> None:
    """Download the whole file in one request (resumable). Reading it remotely with DuckDB
    sends thousands of range requests and Hugging Face rate-limits that (HTTP 429)."""
    target.parent.mkdir(parents=True, exist_ok=True)
    partial = target.with_suffix(target.suffix + ".part")
    headers = {}
    if token := os.getenv("HF_TOKEN"):
        headers["Authorization"] = f"Bearer {token}"

    with httpx.Client(follow_redirects=True, timeout=60.0) as client:
        remote_size = int(client.head(url, headers=headers).headers.get("content-length", 0))
        if target.exists() and target.stat().st_size == remote_size:
            print(f"Using cached {target} ({remote_size / 1024**3:.2f} GB, same size as remote)")
            return

        done = partial.stat().st_size if partial.exists() else 0
        if done:
            headers["Range"] = f"bytes={done}-"
        print(f"Downloading {url}\n  -> {target} ({remote_size / 1024**3:.2f} GB, resuming at {done / 1024**2:.0f} MB)")

        with client.stream("GET", url, headers=headers) as response:
            if response.status_code == 429:
                raise SystemExit(f"Rate limited by Hugging Face, retry after {response.headers.get('retry-after', '?')} s "
                                 "(or set HF_TOKEN in .env).")
            response.raise_for_status()
            if done and response.status_code != 206:  # server ignored Range, start again
                done = 0
            mode = "ab" if done else "wb"
            last_print = 0.0
            with open(partial, mode) as f:
                for chunk in response.iter_bytes(chunk_size=1024 * 1024):
                    f.write(chunk)
                    done += len(chunk)
                    if time.time() - last_print > 2:
                        pct = done / remote_size * 100 if remote_size else 0
                        print(f"\r  {done / 1024**2:,.0f} MB ({pct:.1f} %)", end="", flush=True)
                        last_print = time.time()
        print()
    partial.replace(target)


def connect(source: str) -> duckdb.DuckDBPyConnection:
    con = duckdb.connect()
    if source.startswith(("http://", "https://")):
        con.execute("INSTALL httpfs; LOAD httpfs;")
    con.execute("SET enable_progress_bar = true;")
    return con


def source_columns(con: duckdb.DuckDBPyConnection, source: str) -> dict[str, str]:
    rows = con.execute(f"DESCRIBE SELECT * FROM read_parquet('{source}')").fetchall()
    return {r[0]: r[1] for r in rows}


def build_query(source: str, columns: list[str], countries: list[str], has_obsolete: bool) -> str:
    country_list = ", ".join(f"'{c}'" for c in countries)
    select = ",\n    ".join(f'"{c}"' for c in columns)

    where = [
        "code IS NOT NULL",
        f"list_has_any(countries_tags, [{country_list}])",
        "nutriments IS NOT NULL",
        "len(nutriments) > 0",
    ]
    if has_obsolete:
        where.append("coalesce(obsolete, false) = false")

    return f"""
SELECT
    {select}
FROM read_parquet('{source}')
WHERE {' AND '.join(where)}
"""


def main():
    parser = argparse.ArgumentParser(description="Download OFF products for Pinula")
    parser.add_argument("--source", default=OFF_PARQUET_URL, help="URL or local path of food.parquet")
    parser.add_argument("--cache", type=Path, default=DEFAULT_CACHE, help="Where to keep the downloaded food.parquet")
    parser.add_argument("--remote", action="store_true", help="Query the URL directly instead of downloading it first")
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument(
        "--country",
        action="append",
        dest="countries",
        help="OFF country tag, can be repeated (default: en:czech-republic)",
    )
    parser.add_argument("--describe", action="store_true", help="Only print the source schema")
    args = parser.parse_args()

    countries = args.countries or DEFAULT_COUNTRIES
    if args.source.startswith(("http://", "https://")) and not args.remote:
        download_file(args.source, args.cache)
        args.source = args.cache.as_posix()
    con = connect(args.source)

    print(f"Reading schema of {args.source} ...")
    schema = source_columns(con, args.source)

    if args.describe:
        for name, col_type in schema.items():
            print(f"{name:35} {col_type}")
        return

    for required in ("code", "countries_tags", "nutriments", "product_name"):
        if required not in schema:
            raise SystemExit(f"Required column '{required}' is missing in the source. Run with --describe.")

    columns = [c for c in schema if c not in EXCLUDED_COLUMNS]
    print(f"Keeping {len(columns)} of {len(schema)} columns")

    args.output.parent.mkdir(parents=True, exist_ok=True)
    query = build_query(args.source, columns, countries, "obsolete" in schema)

    print(f"Filtering products for {', '.join(countries)} ...")
    started = time.time()
    con.execute(f"COPY ({query}) TO '{args.output.as_posix()}' (FORMAT parquet, COMPRESSION zstd)")

    count = con.execute(f"SELECT count(*) FROM read_parquet('{args.output.as_posix()}')").fetchone()[0]
    size_mb = args.output.stat().st_size / 1024 / 1024
    print(f"Done in {time.time() - started:.0f} s: {count} products, {size_mb:.1f} MB -> {args.output}")


if __name__ == "__main__":
    main()

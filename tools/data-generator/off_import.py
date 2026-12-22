"""
Import of enriched Open Food Facts products into the ingredients table.

Reads data/enrich/enriched.jsonl, new_bases.json and data/off/off_ingredients.jsonl and writes
one SQL transaction. New base ingredients get the median nutrition of their products.
Everything imported is approved and unchecked, so it shows up in the admin queue.
Products are upserted by barcode, so the script can be run again after more products are enriched.
A product that already exists with another source is left untouched.
OFF categories that mostly lead to one base are written to off_category_mappings (manual mappings are kept).

    1. python off_import.py --user-id <admin guid>
    2. optional: edit data/import/category_mapping.csv (approve = y/n, base_id),
       then python off_import.py --user-id <admin guid> --mapping-csv
    3. pg_dump ...; psql "$PINULA_DB" -v ON_ERROR_STOP=1 -f data/import/import.sql
"""

import argparse
import csv
import json
import statistics
import uuid
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path

import off_enrich as enrich

OUT_DIR = Path("data/import")
IMPORT_FILE = OUT_DIR / "import.sql"
MAPPING_CSV = OUT_DIR / "category_mapping.csv"
REPORT_FILE = OUT_DIR / "report.txt"

PRODUCT_NAMESPACE = uuid.UUID("6f1c2a52-5b0e-4c1e-9d8a-0ff0ff0ff001")
EXCLUDED_KINDS = {"supplement", "not_food"}
NUTRIENTS = ["calories", "proteins", "fats", "saturated_fats", "carbohydrates", "sugars", "fiber", "salt"]
FLAGS = ["is_vegan", "is_vegetarian", "is_gluten_free", "is_lactose_free"]
SOURCE_OFF = 2
TYPE_BASE, TYPE_PRODUCT = 0, 1
CULINARY_UNITS = {"piece", "tbsp", "tsp", "cup", "slice", "glass", "scoop", "pinch", "clove"}
BASE_UNIT_SHARE = 0.3
BASE_ALLERGEN_SHARE = 0.5
MAPPING_MIN_PRODUCTS = 3
MAPPING_MIN_SHARE = 0.6
MAPPING_APPROVE_SHARE = 0.7
MAPPING_COLUMNS = ["approve", "off_category_tag", "base_id", "base_name", "products", "share"]
ROWS_PER_INSERT = 500
DEFAULT_IMAGE = "default_ingredient.png"

INGREDIENT_COLUMNS = ["id", "names", "type", "source", "user_id", "brand", "barcode", "base_ingredient_id",
                      "off_category_tag", "default_unit_id", "shopping_category_id", *NUTRIENTS, *FLAGS,
                      "allergens", "image_url", "nutri_score", "nova_classification", "popularity",
                      "source_updated_at", "is_approved", "checked"]
UPDATE_COLUMNS = [c for c in INGREDIENT_COLUMNS if c not in ("id", "barcode", "user_id", "type", "source")]


def sql_text(value) -> str:
    if value is None:
        return "NULL"
    return "'" + str(value).replace("'", "''") + "'"


def sql_bool(value) -> str:
    return "NULL" if value is None else ("true" if value else "false")


def sql_number(value, digits: int = 3) -> str:
    return "0" if value is None else f"{round(float(value), digits):g}"


def sql_names(cs: str, en: str) -> str:
    return sql_text(json.dumps({"cs": cs, "en": en or cs}, ensure_ascii=False)) + "::jsonb"


def sql_array(values: list[str]) -> str:
    return "ARRAY[" + ", ".join(sql_text(v) for v in values) + "]::text[]" if values else "'{}'::text[]"


def unit_ref(code: str) -> str:
    return f"(SELECT id FROM units WHERE code = {sql_text(code)})"


def category_ref(code: str | None) -> str:
    return f"(SELECT id FROM shopping_categories WHERE code = {sql_text(code or 'UNCATEGORIZED')})"


def product_id(barcode: str) -> str:
    return str(uuid.uuid5(PRODUCT_NAMESPACE, f"off:{barcode}"))


def common_flag(values: list) -> bool | None:
    known = set(values)
    return known.pop() if len(known) == 1 else None


def unit_rows(record: dict, off: dict) -> dict[str, float]:
    density = record.get("density_g_per_ml") or 1.0
    units = {"g": 1.0, "kg": 1000.0}
    if record["default_unit"] == "ml" or off.get("package_unit") == "ml":
        units.update(ml=density, l=density * 1000)
    for unit in record["units"]:
        if unit["unit"] in CULINARY_UNITS and unit["grams"] and unit["grams"] > 0:
            units[unit["unit"]] = unit["grams"]
    package = off.get("package_quantity")
    if package and package > 0:
        units["package"] = package * (density if off.get("package_unit") == "ml" else 1.0)
    serving = off.get("serving_quantity")
    if serving and serving > 0:
        units["serving"] = serving
    return units


def load_records(products: dict[str, dict]) -> tuple[list[dict], Counter]:
    skipped = Counter()
    records = []
    with open(enrich.RESULT_FILE, encoding="utf-8") as f:
        for line in f:
            record = json.loads(line)
            if record["kind"] in EXCLUDED_KINDS:
                skipped[record["kind"]] += 1
            elif record["barcode"] not in products:
                skipped["missing in OFF export"] += 1
            else:
                records.append(record)
    return records, skipped


def base_id_of(record: dict) -> str | None:
    base = record["base"]
    return base.get("id") if base["type"] in ("existing", "new") else None


def new_base_rows(records: list[dict], products: dict[str, dict], new_bases: dict[str, dict]) -> list[dict]:
    members = defaultdict(list)
    for record in records:
        if record["base"]["type"] == "new" and record["base"].get("id"):
            members[record["base"]["id"]].append(record)
    rows = []
    for entry in new_bases.values():
        group = members.get(entry.get("id"), [])
        if not group:
            continue
        offs = [products[r["barcode"]] for r in group]
        nutrition = {}
        for nutrient in NUTRIENTS:
            values = [o[nutrient] for o in offs if o.get(nutrient) is not None]
            nutrition[nutrient] = statistics.median(values) if values else 0
        allergen_counts = Counter(a for r in group for a in r["allergens"])
        unit_values = defaultdict(list)
        for record in group:
            for unit in record["units"]:
                if unit["unit"] in CULINARY_UNITS and unit["grams"] and unit["grams"] > 0:
                    unit_values[unit["unit"]].append(unit["grams"])
        default_unit = Counter(r["default_unit"] for r in group).most_common(1)[0][0]
        densities = [r["density_g_per_ml"] for r in group if r.get("density_g_per_ml")]
        density = statistics.median(densities) if densities else 1.0
        units = {"g": 1.0, "kg": 1000.0}
        if default_unit == "ml":
            units.update(ml=density, l=density * 1000)
        units.update({u: statistics.median(v) for u, v in unit_values.items()
                      if len(v) >= max(1, BASE_UNIT_SHARE * len(group))})
        rows.append({
            "id": entry["id"], "name_cs": entry["name_cs"], "name_en": entry["name_en"],
            "category": Counter(r["shopping_category"] for r in group).most_common(1)[0][0],
            "default_unit": default_unit, "nutrition": nutrition,
            "flags": {f: common_flag([r[f] for r in group]) for f in FLAGS},
            "allergens": sorted(a for a, n in allergen_counts.items() if n >= BASE_ALLERGEN_SHARE * len(group)),
            "popularity": sum(o.get("unique_scans") or 0 for o in offs),
            "units": units, "products": len(group),
        })
    return rows


def ingredient_values(row: dict) -> str:
    return "(" + ", ".join(row[c] for c in INGREDIENT_COLUMNS) + ")"


def base_sql_row(base: dict, user_id: str) -> dict:
    return {
        "id": sql_text(base["id"]), "names": sql_names(base["name_cs"], base["name_en"]),
        "type": str(TYPE_BASE), "source": str(SOURCE_OFF), "user_id": sql_text(user_id),
        "brand": "NULL", "barcode": "NULL", "base_ingredient_id": "NULL", "off_category_tag": "NULL",
        "default_unit_id": unit_ref(usable_default_unit(base["default_unit"], base["units"])),
        "shopping_category_id": category_ref(base["category"]),
        **{n: sql_number(base["nutrition"][n]) for n in NUTRIENTS},
        **{f: sql_bool(base["flags"][f]) for f in FLAGS},
        "allergens": sql_array(base["allergens"]), "image_url": sql_text(DEFAULT_IMAGE),
        "nutri_score": "NULL", "nova_classification": "NULL", "popularity": str(base["popularity"]),
        "source_updated_at": "NULL", "is_approved": "true", "checked": "false",
    }


def usable_default_unit(default_unit: str, units: dict[str, float]) -> str:
    if default_unit in units:
        return default_unit
    if default_unit == "piece":
        for fallback in ("package", "serving"):
            if fallback in units:
                units["piece"] = units[fallback]
                return "piece"
    return "g"


def product_sql_row(record: dict, off: dict, units: dict[str, float], user_id: str) -> dict:
    modified = off.get("off_last_modified_t")
    updated = datetime.fromtimestamp(modified, timezone.utc).strftime("%Y-%m-%d %H:%M:%S+00") if modified else None
    divisor = (record.get("density_g_per_ml") or 1.0) if off.get("nutrition_data_per") == "100ml" else 1.0
    return {
        "id": sql_text(product_id(record["barcode"])), "names": sql_names(record["name_cs"], record["name_en"]),
        "type": str(TYPE_PRODUCT), "source": str(SOURCE_OFF), "user_id": sql_text(user_id),
        "brand": sql_text((off.get("brand") or "")[:200] or None), "barcode": sql_text(record["barcode"]),
        "base_ingredient_id": sql_text(base_id_of(record)), "off_category_tag": sql_text(off.get("off_category_tag")),
        "default_unit_id": unit_ref(usable_default_unit(record["default_unit"], units)),
        "shopping_category_id": category_ref(record["shopping_category"]),
        **{n: sql_number(off[n] / divisor if off.get(n) is not None else None) for n in NUTRIENTS},
        **{f: sql_bool(record[f]) for f in FLAGS},
        "allergens": sql_array(sorted(record["allergens"])), "image_url": sql_text(off.get("image_url") or DEFAULT_IMAGE),
        "nutri_score": sql_text(off.get("nutri_score")), "nova_classification": sql_text(off.get("nova_classification")),
        "popularity": str(off.get("unique_scans") or 0), "source_updated_at": sql_text(updated),
        "is_approved": "true", "checked": "false",
    }


def insert_statements(rows: list[dict], conflict: str) -> list[str]:
    updates = ", ".join(f"{c} = EXCLUDED.{c}" for c in UPDATE_COLUMNS)
    statements = []
    for start in range(0, len(rows), ROWS_PER_INSERT):
        chunk = rows[start:start + ROWS_PER_INSERT]
        statements.append(
            f"INSERT INTO ingredients ({', '.join(INGREDIENT_COLUMNS)})\nVALUES\n"
            + ",\n".join(ingredient_values(r) for r in chunk)
            + f"\n{conflict} DO UPDATE SET {updates}\nWHERE ingredients.source = {SOURCE_OFF};")
    return statements


def unit_statements(units: dict[str, dict[str, float]]) -> list[str]:
    pairs = [(ingredient_id, code, grams) for ingredient_id, values in units.items() for code, grams in values.items()]
    statements = []
    for start in range(0, len(pairs), ROWS_PER_INSERT * 4):
        chunk = pairs[start:start + ROWS_PER_INSERT * 4]
        values = ",\n".join(f"('{i}'::uuid, {sql_text(c)}, {round(g, 6)})" for i, c, g in chunk)
        statements.append(
            "INSERT INTO ingredient_units (unit_id, ingredient_id, amount_in_grams)\n"
            f"SELECT u.id, v.ingredient_id, v.grams\nFROM (VALUES\n{values}\n) AS v(ingredient_id, code, grams)\n"
            "JOIN units u ON u.code = v.code\n"
            "JOIN ingredients i ON i.id = v.ingredient_id AND i.source = 2\n"
            "ON CONFLICT (unit_id, ingredient_id) DO UPDATE SET amount_in_grams = EXCLUDED.amount_in_grams;")
    return statements


def base_popularity_statement() -> str:
    return ("UPDATE ingredients b SET popularity = p.total\n"
            "FROM (SELECT base_ingredient_id, sum(popularity) AS total FROM ingredients\n"
            f"      WHERE type = {TYPE_PRODUCT} AND base_ingredient_id IS NOT NULL GROUP BY base_ingredient_id) p\n"
            f"WHERE b.id = p.base_ingredient_id AND b.type = {TYPE_BASE};")


def category_mapping(records: list[dict], products: dict[str, dict]) -> list[dict]:
    by_tag = defaultdict(Counter)
    for record in records:
        tag = products[record["barcode"]].get("off_category_tag")
        if tag and base_id_of(record):
            by_tag[tag][(base_id_of(record), record["base"].get("name_cs") or record["base"].get("new_name_cs"))] += 1
    mapping = []
    for tag, counts in sorted(by_tag.items()):
        total = sum(counts.values())
        (base_id, name), count = counts.most_common(1)[0]
        if total >= MAPPING_MIN_PRODUCTS and count / total >= MAPPING_MIN_SHARE:
            mapping.append({"approve": "y" if count / total >= MAPPING_APPROVE_SHARE else "n",
                            "off_category_tag": tag, "base_id": base_id, "base_name": name,
                            "products": total, "share": round(count / total, 2)})
    return mapping


def read_mapping_csv() -> list[dict]:
    with open(MAPPING_CSV, encoding="utf-8") as f:
        return list(csv.DictReader(f))


def mapping_statement(mapping: list[dict]) -> list[str]:
    approved = [m for m in mapping if m["approve"].strip().lower() == "y"]
    if not approved:
        return []
    values = ",\n".join(f"({sql_text(m['off_category_tag'])}, '{m['base_id']}'::uuid)" for m in approved)
    return ["INSERT INTO off_category_mappings (off_category_tag, base_ingredient_id)\n"
            f"SELECT v.tag, v.base_id\nFROM (VALUES\n{values}\n) AS v(tag, base_id)\n"
            "JOIN ingredients i ON i.id = v.base_id AND i.type = 0\n"
            "ON CONFLICT (off_category_tag) DO UPDATE\n"
            "SET base_ingredient_id = EXCLUDED.base_ingredient_id, updated_at = CURRENT_TIMESTAMP\n"
            "WHERE NOT off_category_mappings.is_manual;"]


def run(args):
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    products = {p["barcode"]: p for p in enrich.load_off_products()}
    records, skipped = load_records(products)
    new_bases = enrich.load_new_bases()
    unresolved = sum(1 for r in records if r["base"]["type"] == "new" and not r["base"].get("id"))
    if unresolved:
        raise SystemExit(f"{unresolved} products point to new bases without id, run off_consolidate.py new-apply first")

    bases = new_base_rows(records, products, new_bases)
    statements = ["BEGIN;"]
    statements += insert_statements([base_sql_row(b, args.user_id) for b in bases], "ON CONFLICT (id)")
    units = {b["id"]: b["units"] for b in bases}
    units.update({product_id(r["barcode"]): unit_rows(r, products[r["barcode"]]) for r in records})
    statements += insert_statements(
        [product_sql_row(r, products[r["barcode"]], units[product_id(r["barcode"])], args.user_id) for r in records],
        "ON CONFLICT (barcode) WHERE barcode IS NOT NULL")
    statements += unit_statements(units)
    statements.append(base_popularity_statement())

    if args.mapping_csv:
        mapping = read_mapping_csv()
    else:
        mapping = category_mapping(records, products)
        with open(MAPPING_CSV, "w", encoding="utf-8", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=MAPPING_COLUMNS)
            writer.writeheader()
            writer.writerows(mapping)
    statements += mapping_statement(mapping)
    statements.append("COMMIT;")
    IMPORT_FILE.write_text("\n\n".join(statements) + "\n", encoding="utf-8")

    types = Counter(r["base"]["type"] for r in records)
    report = [
        f"products: {len(records)} (base existing {types['existing']}, new {types['new']}, none {types['none']})",
        f"skipped: {dict(skipped)}",
        f"new bases: {len(bases)} (single product {sum(1 for b in bases if b['products'] == 1)})",
        f"unit rows: {sum(len(u) for u in units.values())}",
        f"category mappings: {sum(1 for m in mapping if m['approve'].strip().lower() == 'y')} approved of {len(mapping)}",
        f"-> {IMPORT_FILE}, {MAPPING_CSV}",
    ]
    REPORT_FILE.write_text("\n".join(report) + "\n", encoding="utf-8")
    print("\n".join(report))


def main():
    parser = argparse.ArgumentParser(description="Generate SQL that imports enriched OFF products")
    parser.add_argument("--user-id", required=True, help="Owner of imported ingredients")
    parser.add_argument("--mapping-csv", action="store_true", help="Use the edited category_mapping.csv")
    run(parser.parse_args())


if __name__ == "__main__":
    main()

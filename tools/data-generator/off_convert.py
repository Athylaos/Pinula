"""
Stage 2: convert downloaded OFF products to Pinula's ingredient structure.

No AI and no API calls here, only deterministic cleaning, so the result can be checked
and re-generated at any time. Output (all in data/off/):

    off_ingredients.jsonl   one cleaned product per line, fields named after Ingredient
    off_rejected.jsonl      products that were dropped, with the reason
    off_categories.csv      most specific OFF category -> product counts (input for base mapping)
    off_coverage.txt        how often each field is filled (input for the entity changes)

Usage:
    python off_convert.py [--input data/off/off_products.parquet]
"""

import argparse
import csv
import json
import re
from collections import Counter, defaultdict
from pathlib import Path

import pyarrow.parquet as pq

DATA_DIR = Path("data/off")
DEFAULT_INPUT = DATA_DIR / "off_products.parquet"

# Brand values that mean "no brand" in OFF data
NO_BRAND_TAGS = {
    "bez-znacky", "bez-znacky-", "neznama-znacka", "no-brand", "unbranded",
    "sans-marque", "generic", "generique", "none", "unknown", "-",
}

MAIN_MARKET = "en:czech-republic"

# Nutriments already mapped to Ingredient columns or not real nutrients
MAPPED_NUTRIMENTS = {
    "energy", "energy-kj", "energy-kcal", "energy-from-fat", "proteins", "fat", "saturated-fat",
    "carbohydrates", "sugars", "fiber", "salt", "sodium",
}
IGNORED_NUTRIMENT_PREFIXES = ("nutrition-score", "nova-group", "carbon-footprint", "fruits-vegetables")

ECO_GRADES = {"a-plus", "a", "b", "c", "d", "e", "f"}

LIQUID_QUANTITY_RE = re.compile(r"\d\s*(ml|cl|dl|l)\b", re.IGNORECASE)

# Plausibility limits per 100 g / 100 ml
MAX_KCAL = 950
MAX_MACRO = 100
ENERGY_TOLERANCE = 0.25      # 25 % difference between declared and computed kcal
ENERGY_CHECK_FROM_KCAL = 20  # ignore the check for almost zero-calorie products


# ---------------------------------------------------------------------------
# Helpers for the OFF Parquet format (nested lists of structs).
# They also accept the JSONL/API format (plain strings and dicts), so the same
# code works for products fetched from the API later.
# ---------------------------------------------------------------------------

def localized_texts(value) -> dict[str, str]:
    """product_name -> {"main": "...", "cs": "...", "en": "..."}"""
    if value is None:
        return {}
    if isinstance(value, str):
        return {"main": value.strip()} if value.strip() else {}
    texts = {}
    for item in value:
        lang, text = item.get("lang"), (item.get("text") or "").strip()
        if lang and text:
            texts[lang] = text
    return texts


def nutriment_map(value) -> dict[str, float]:
    """nutriments -> {"energy-kcal": 52.0, "proteins": 3.4, ...} (values per 100 g/ml)"""
    if value is None:
        return {}
    result = {}
    if isinstance(value, dict):  # JSONL/API format: {"proteins_100g": 3.4, ...}
        for key, v in value.items():
            if key.endswith("_100g") and isinstance(v, (int, float)):
                result[key[:-5]] = float(v)
        return result
    for item in value:
        name, v = item.get("name"), item.get("100g")
        if name and v is not None:
            result[name] = float(v)
    return result


def other_nutriments(value) -> dict[str, float]:
    """Everything except the macros we store in columns: vitamins, minerals, cholesterol, alcohol, ..."""
    return {
        name: round(v, 6)
        for name, v in nutriment_map(value).items()
        if name not in MAPPED_NUTRIMENTS and not name.startswith(IGNORED_NUTRIMENT_PREFIXES)
    }


def prepared_kcal(value) -> float | None:
    """Products like soup powders often only have values for the prepared meal."""
    if not isinstance(value, list):
        return None
    for item in value:
        if item.get("name") == "energy-kcal" and item.get("prepared_100g") is not None:
            return float(item["prepared_100g"])
    return None


def strip_prefix(tags) -> list[str]:
    return [t.split(":", 1)[1] if ":" in t else t for t in (tags or [])]


def most_specific_category(tags) -> str | None:
    """OFF keeps category tags from general to specific, the last English one is the leaf."""
    english = [t.lower() for t in (tags or []) if t.lower().startswith("en:")]
    return english[-1] if english else None


def off_image_url(code: str, images, lang: str | None) -> str | None:
    if not images:
        return None
    if isinstance(images, dict):  # JSONL/API format
        images = [{"key": k, **v} for k, v in images.items() if isinstance(v, dict)]

    by_key = {img.get("key"): img for img in images if img.get("key")}
    for key in (f"front_{lang}", "front_cs", "front_en"):
        if key in by_key and by_key[key].get("rev") is not None:
            break
    else:
        key = next((k for k in by_key if k.startswith("front_") and by_key[k].get("rev") is not None), None)
        if key is None:
            return None

    folder = code
    if len(code) > 8:
        padded = code.zfill(13)
        folder = f"{padded[0:3]}/{padded[3:6]}/{padded[6:9]}/{padded[9:]}"
    return f"https://images.openfoodfacts.org/images/products/{folder}/{key}.{by_key[key]['rev']}.400.jpg"


def tri_state(tags, positive: str, negative: str) -> bool | None:
    tags = set(tags or [])
    if positive in tags:
        return True
    if negative in tags:
        return False
    return None


# ---------------------------------------------------------------------------
# Conversion
# ---------------------------------------------------------------------------

def convert(row: dict) -> tuple[dict | None, str | None]:
    code = (row.get("code") or "").strip()
    if not code.isdigit():
        return None, "invalid_barcode"

    texts = localized_texts(row.get("product_name"))
    main_lang = row.get("lang")
    if "main" in texts and main_lang and main_lang not in texts:
        texts[main_lang] = texts["main"]
    names = {lang: text for lang, text in texts.items() if lang != "main"}
    if not names and "main" in texts:
        names["en"] = texts["main"]
    if not names:
        return None, "no_name"

    n = nutriment_map(row.get("nutriments"))
    kcal = n.get("energy-kcal")
    if kcal is None and n.get("energy-kj") is not None:
        kcal = n["energy-kj"] / 4.184
    if kcal is None and n.get("energy") is not None:  # "energy" is in kJ
        kcal = n["energy"] / 4.184
    if row.get("no_nutrition_data"):
        return None, "no_nutrition_data"
    if kcal is None:
        return None, "no_energy_prepared_only" if prepared_kcal(row.get("nutriments")) is not None else "no_energy"

    salt = n.get("salt")
    if salt is None and n.get("sodium") is not None:
        salt = n["sodium"] * 2.5

    nutrition = {
        "calories": kcal,
        "proteins": n.get("proteins"),
        "fats": n.get("fat"),
        "saturated_fats": n.get("saturated-fat"),
        "carbohydrates": n.get("carbohydrates"),
        "sugars": n.get("sugars"),
        "fiber": n.get("fiber"),
        "salt": salt,
    }

    if not 0 <= kcal <= MAX_KCAL:
        return None, "kcal_out_of_range"
    for key, v in nutrition.items():
        if key != "calories" and v is not None and not 0 <= v <= MAX_MACRO:
            return None, f"{key}_out_of_range"
    if row.get("nutrition_data_per") == "serving":
        quality_flags_pre = ["per_serving_converted"]  # OFF computed per-100 g values from a serving
    else:
        quality_flags_pre = []
    if all(nutrition[k] is None for k in ("proteins", "fats", "carbohydrates")):
        return None, "no_macros"

    quality_flags = quality_flags_pre
    p, f, c = (nutrition[k] or 0 for k in ("proteins", "fats", "carbohydrates"))
    computed = 4 * p + 4 * c + 9 * f + 2 * (nutrition["fiber"] or 0)
    if kcal >= ENERGY_CHECK_FROM_KCAL and abs(computed - kcal) / kcal > ENERGY_TOLERANCE:
        quality_flags.append("energy_mismatch")
    if p + f + c > 105:
        quality_flags.append("macros_over_100")
    if (nutrition["sugars"] or 0) > (nutrition["carbohydrates"] or 0) + 0.5:
        quality_flags.append("sugars_over_carbs")
    if (nutrition["saturated_fats"] or 0) > (nutrition["fats"] or 0) + 0.5:
        quality_flags.append("saturated_over_fat")
    # OFF's own checks, e.g. "en:energy-value-in-kcal-does-not-match-value-in-kj"
    quality_flags += [f"off:{t}" for t in strip_prefix(row.get("data_quality_errors_tags"))]

    brand_tags = [t for t in (row.get("brands_tags") or []) if t]
    real_brands = [t for t in strip_prefix(brand_tags) if t not in NO_BRAND_TAGS]
    brand = None
    if real_brands and row.get("brands"):
        brand = row["brands"].split(",")[0].strip() or None

    quantity_text = row.get("quantity") or ""
    is_liquid = (row.get("product_quantity_unit") or "").lower() == "ml" or bool(
        LIQUID_QUANTITY_RE.search(quantity_text)
    )

    analysis = row.get("ingredients_analysis_tags") or []
    labels = row.get("labels_tags") or []
    allergens = strip_prefix(row.get("allergens_tags"))

    gluten_free = True if {"en:no-gluten", "en:gluten-free"} & set(labels) else (False if "gluten" in allergens else None)
    lactose_free = True if {"en:no-lactose", "en:lactose-free"} & set(labels) else (False if "milk" in allergens else None)

    def to_float(v):
        try:
            return float(v) if v is not None else None
        except (TypeError, ValueError):
            return None

    properties = row.get("categories_properties") or {}
    packagings = row.get("packagings") or []
    units_in_pack = next((p.get("number_of_units") for p in packagings if p.get("number_of_units")), None)
    ingredients_n = row.get("ingredients_n")

    nova = row.get("nova_group")
    nutri = (row.get("nutriscore_grade") or "").lower()

    return {
        "barcode": code,
        "names": names,
        "generic_names": {k: v for k, v in localized_texts(row.get("generic_name")).items() if k != "main"},
        "brand": brand,
        "is_branded": bool(real_brands),
        "off_category_tag": most_specific_category(row.get("categories_tags")),
        "categories_tags": [t.lower() for t in (row.get("categories_tags") or [])],
        # CIQUAL = French generic food table; same code => same generic food (base ingredient hint)
        "ciqual_food_code": properties.get("ciqual_food_code"),
        "ciqual_food_names": [n for n in strip_prefix(row.get("ciqual_food_name_tags")) if n != "unknown"],
        "agribalyse_food_code": properties.get("agribalyse_food_code") or properties.get("agribalyse_proxy_food_code"),
        "ingredients_texts": {k: v for k, v in localized_texts(row.get("ingredients_text")).items() if k != "main"},
        "ingredients_tags": row.get("ingredients_tags") or [],
        "ingredients_n": ingredients_n,
        "is_single_ingredient": ingredients_n == 1,
        "additives": strip_prefix(row.get("additives_tags")),
        "with_sweeteners": bool(row.get("with_sweeteners")),
        "food_groups_tags": row.get("food_groups_tags") or [],
        "default_unit_code": "ml" if is_liquid else "g",
        **{k: round(v, 3) if v is not None else None for k, v in nutrition.items()},
        "other_nutrients": other_nutriments(row.get("nutriments")),
        "nutrition_data_per": row.get("nutrition_data_per"),
        "nutrient_levels": strip_prefix(row.get("nutrient_levels_tags")),
        "is_vegan": tri_state(analysis, "en:vegan", "en:non-vegan"),
        "is_vegetarian": tri_state(analysis, "en:vegetarian", "en:non-vegetarian"),
        "is_gluten_free": gluten_free,
        "is_lactose_free": lactose_free,
        "allergens": allergens,
        "traces": strip_prefix(row.get("traces_tags")),
        "labels": strip_prefix(labels),
        "nutri_score": nutri if nutri in {"a", "b", "c", "d", "e"} else None,
        "nutri_score_value": row.get("nutriscore_score"),
        "eco_score": eco if (eco := (row.get("environmental_score_grade") or "").lower()) in ECO_GRADES else None,
        "nova_classification": int(nova) if nova in (1, 2, 3, 4, 1.0, 2.0, 3.0, 4.0) else None,
        "quantity_text": quantity_text or None,
        "package_quantity": to_float(row.get("product_quantity")),
        "package_unit": (row.get("product_quantity_unit") or None),
        "serving_size_text": row.get("serving_size") or None,
        "serving_quantity": to_float(row.get("serving_quantity")),
        "units_in_package": units_in_pack,
        "packaging_shapes": strip_prefix(row.get("packaging_shapes_tags")),
        "origins": strip_prefix(row.get("origins_tags")),
        # main_countries_tags is empty in the export, so use "sold only here" instead
        "sold_only_in_cz": (row.get("countries_tags") or []) == [MAIN_MARKET],
        "stores": strip_prefix(row.get("stores_tags")),
        "image_url": off_image_url(code, row.get("images"), main_lang),
        "completeness": to_float(row.get("completeness")),
        "unique_scans": row.get("unique_scans_n"),
        "scans": row.get("scans_n"),
        "popularity_key": row.get("popularity_key"),
        "off_created_t": row.get("created_t"),
        "off_last_modified_t": row.get("last_modified_t"),
        "quality_flags": quality_flags,
    }, None


def is_filled(value) -> bool:
    return value not in (None, "", [], {})


def main():
    parser = argparse.ArgumentParser(description="Convert OFF products to Pinula ingredients")
    parser.add_argument("--input", type=Path, default=DEFAULT_INPUT)
    parser.add_argument("--output-dir", type=Path, default=DATA_DIR)
    args = parser.parse_args()
    out = args.output_dir
    out.mkdir(parents=True, exist_ok=True)

    reader = pq.ParquetFile(args.input).iter_batches(batch_size=5000)

    best: dict[str, dict] = {}  # barcode -> newest product
    rejected = Counter()
    total = 0

    with open(out / "off_rejected.jsonl", "w", encoding="utf-8") as rej_file:
        for batch in reader:
            for row in batch.to_pylist():
                total += 1
                item, reason = convert(row)
                if item is None:
                    rejected[reason] += 1
                    rej_file.write(json.dumps({"code": row.get("code"), "reason": reason}, ensure_ascii=False) + "\n")
                    continue
                previous = best.get(item["barcode"])
                if previous is None or (item["off_last_modified_t"] or 0) > (previous["off_last_modified_t"] or 0):
                    best[item["barcode"]] = item

    items = sorted(best.values(), key=lambda i: -(i["unique_scans"] or 0))

    with open(out / "off_ingredients.jsonl", "w", encoding="utf-8") as f:
        for item in items:
            f.write(json.dumps(item, ensure_ascii=False) + "\n")

    # Categories: what the base ingredient mapping will work with
    categories = defaultdict(lambda: {"products": 0, "unbranded": 0, "single": 0, "example": None, "ciqual": Counter()})
    for item in items:
        cat = categories[item["off_category_tag"] or "(none)"]
        cat["products"] += 1
        cat["unbranded"] += 0 if item["is_branded"] else 1
        cat["single"] += 1 if item["is_single_ingredient"] else 0
        for name in item["ciqual_food_names"]:
            cat["ciqual"][name] += 1
        cat["example"] = cat["example"] or next(iter(item["names"].values()))
    with open(out / "off_categories.csv", "w", encoding="utf-8", newline="") as f:
        writer = csv.writer(f)
        writer.writerow(["off_category_tag", "products", "unbranded", "single_ingredient", "top_ciqual_name", "example"])
        for tag, c in sorted(categories.items(), key=lambda kv: -kv[1]["products"]):
            top_ciqual = c["ciqual"].most_common(1)[0][0] if c["ciqual"] else ""
            writer.writerow([tag, c["products"], c["unbranded"], c["single"], top_ciqual, c["example"]])

    # Coverage: how often each field has a value
    fields = list(items[0].keys()) if items else []
    lines = [f"Products read: {total}", f"Converted: {len(items)} (duplicates removed: {total - sum(rejected.values()) - len(items)})",
             f"Rejected: {sum(rejected.values())}"]
    lines += [f"  {reason:28} {count}" for reason, count in rejected.most_common()]
    lines += ["", "Field coverage:"]
    for field in fields:
        filled = sum(1 for i in items if is_filled(i[field]))
        lines.append(f"  {field:24} {filled / len(items):6.1%}")
    flags = Counter(flag for i in items for flag in i["quality_flags"])
    lines += ["", "Quality flags (top 30):"] + [f"  {flag:60} {count}" for flag, count in flags.most_common(30)]
    nutrients = Counter(name for i in items for name in i["other_nutrients"])
    lines += ["", "Other nutrients (top 30):"] + [f"  {name:30} {count / len(items):6.1%}" for name, count in nutrients.most_common(30)]
    lines += ["", f"Distinct categories: {len(categories)}",
              f"Names in cs: {sum('cs' in i['names'] for i in items)}, in cs or en: {sum(('cs' in i['names'] or 'en' in i['names']) for i in items)}",
              f"Unbranded products: {sum(1 for i in items if not i['is_branded'])}"]

    report = "\n".join(lines)
    (out / "off_coverage.txt").write_text(report + "\n", encoding="utf-8")
    print(report)


if __name__ == "__main__":
    main()

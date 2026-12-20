"""
One-off cleanup of the generic ingredient catalogue before OFF products are mapped to it.

Too specific ingredients ("Smetana ... 12 % tuku") are grouped under a more general base
ingredient. They are not deleted.

    1. psql "$PINULA_DB" -f sql/export_ingredients.sql > data/consolidate/ingredients.csv
    2. python off_consolidate.py propose [--provider gemini|claude] [--model ...]
    3. edit data/consolidate/review.csv (approve = y/n, new names; a new name on a base row renames it)
    4. python off_consolidate.py apply --user-id <admin guid>
    5. pg_dump ...; psql "$PINULA_DB" -f data/consolidate/apply.sql

Natural names for the remaining base ingredients ("Olej olivový" -> "Olivový olej").
The old Czech name is kept in names["cs_alt"] so search still finds it.

    1. export again (step 1 above)
    2. python off_consolidate.py rename [--provider gemini|claude] [--model ...]
    3. edit data/consolidate/rename.csv (approve = y/n, new names)
    4. python off_consolidate.py rename-apply
    5. pg_dump ...; psql "$PINULA_DB" -f data/consolidate/rename.sql
"""

import argparse
import csv
import json
import re
import statistics
import uuid
from collections import Counter, defaultdict
from pathlib import Path

from pydantic import BaseModel

from ai_client import generate

DATA_DIR = Path("data/consolidate")
EXPORT_FILE = DATA_DIR / "ingredients.csv"
PROPOSAL_FILE = DATA_DIR / "proposal.json"
REVIEW_FILE = DATA_DIR / "review.csv"
APPLY_FILE = DATA_DIR / "apply.sql"
RENAME_FILE = DATA_DIR / "rename.csv"
RENAME_SQL_FILE = DATA_DIR / "rename.sql"

NUTRIENTS = ["calories", "proteins", "fats", "saturated_fats", "carbohydrates", "sugars", "fiber", "salt"]
FLAGS = ["is_vegan", "is_vegetarian", "is_gluten_free", "is_lactose_free"]
USES = ["recipe_uses", "meal_plan_uses", "inventory_uses", "shopping_uses"]

DETAIL_PATTERNS = {
    "comma": re.compile(r","),
    "percent": re.compile(r"\d\s*%"),
    "brackets": re.compile(r"[()]"),
    "average": re.compile(r"průměr", re.IGNORECASE),
    "model_recipe": re.compile(r"modelov", re.IGNORECASE),
}

REVIEW_COLUMNS = ["approve", "group", "role", "ref", "id", "name_cs", "name_en", "new_name_cs", "new_name_en",
                  "total_uses", "detail_flags", "note"]


class Group(BaseModel):
    base_ref: str | None
    new_base_name_cs: str | None
    new_base_name_en: str | None
    member_refs: list[str]


class ConsolidationResult(BaseModel):
    groups: list[Group]
    hide_refs: list[str]


class Rename(BaseModel):
    ref: str
    name_cs: str
    name_en: str


class RenameResult(BaseModel):
    items: list[Rename]


PROMPT = """You clean up a Czech ingredient catalogue for a recipe app.
Many ingredients come from a nutrition database and are needlessly specific
(exact fat percentage, "průměr", processing details, model recipes).

INGREDIENTS (ref|czech name|english name):
{ingredients}

TASK
1. Group ingredients that a recipe author would treat as the same ingredient.
   For each group pick the base:
   - base_ref = the member whose name is already general enough, or
   - base_ref = null and new_base_name_cs / new_base_name_en when no member is general enough.
   member_refs = all other members of the group (never the base itself).
2. Keep separate what changes how the ingredient is used in cooking: different plant or animal,
   different cut of meat, fresh vs. dried / powdered / smoked / pickled, whole vs. flour,
   milk and cream classes (skimmed / semi-skimmed / whole, cooking vs. whipping cream).
3. A group must contain at least two ingredients. Ingredients that stay alone are not listed.
4. Every ref may appear at most once in the whole result.
5. hide_refs: prepared dishes and model recipes that are not ingredients.
6. New names: Czech, sentence case, written the way a recipe would name the ingredient.
"""


RENAME_PROMPT = """You rename the generic ingredients of a Czech recipe app to the names a Czech cook
would write in a recipe or a shopping list.

INGREDIENTS (ref|current czech name|current english name):
{ingredients}

RULES
1. Natural word order: "Olivový olej" not "Olej olivový", "Vepřový bok" not "Maso vepřové, bok",
   "Kardamom" not "Koření, kardamom", "Hladká mouka" not "Mouka pšeničná, hladká".
2. Keep every detail that tells the ingredient apart from other items in the list
   (dried, smoked, frozen, whole grain, fat level). Two items must never end up with the same name.
3. Drop database noise: "průměr", "syrový" when raw is the normal state, Latin names,
   "modelová receptura", duplicated commas. Write fat as "30 % tuku".
4. Czech sentence case, no brands, no trailing punctuation. Keep singular or plural as it is
   unless it sounds unnatural.
5. name_en: the natural English name of the same ingredient.
6. Return only the ingredients whose Czech or English name should change.
"""

RENAME_COLUMNS = ["approve", "ref", "id", "old_cs", "old_en", "new_cs", "new_en", "note"]


def read_export() -> list[dict]:
    with open(EXPORT_FILE, encoding="utf-8") as f:
        rows = list(csv.DictReader(f))
    for index, row in enumerate(rows, start=1):
        row["ref"] = f"B{index:03d}"
        row["total_uses"] = sum(int(row[u] or 0) for u in USES)
        name = row["name_cs"] or row["name_en"] or ""
        row["detail_flags"] = " ".join(flag for flag, pattern in DETAIL_PATTERNS.items() if pattern.search(name))
    return rows


def validate(result: ConsolidationResult, refs: set[str]) -> list[str]:
    errors = []
    seen = Counter()
    for i, group in enumerate(result.groups, start=1):
        group_refs = group.member_refs + ([group.base_ref] if group.base_ref else [])
        seen.update(group_refs)
        unknown = [r for r in group_refs if r not in refs]
        if unknown:
            errors.append(f"group {i}: unknown refs {unknown}")
        if not group.base_ref and not (group.new_base_name_cs and group.new_base_name_en):
            errors.append(f"group {i}: no base_ref and no new base name")
        if group.base_ref and group.base_ref in group.member_refs:
            errors.append(f"group {i}: base_ref is also a member")
    seen.update(result.hide_refs)
    errors += [f"ref {r} used {n} times" for r, n in seen.items() if n > 1]
    errors += [f"unknown hide ref {r}" for r in result.hide_refs if r not in refs]
    return errors


def propose(args):
    rows = read_export()
    by_ref = {r["ref"]: r for r in rows}
    listing = "\n".join(f"{r['ref']}|{r['name_cs']}|{r['name_en']}" for r in rows)
    prompt = PROMPT.format(ingredients=listing)

    print(f"Sending {len(rows)} ingredients to {args.provider} ...")
    result = generate(prompt, ConsolidationResult, args.provider, args.model, max_tokens=args.max_tokens)

    errors = validate(result, set(by_ref))
    PROPOSAL_FILE.write_text(result.model_dump_json(indent=2), encoding="utf-8")
    if errors:
        print("The proposal has problems, rows involved are marked approve=n:")
        print("\n".join(f"  {e}" for e in errors))

    broken_refs = {ref for e in errors for ref in re.findall(r"B\d{3}", e)}
    review = []
    for number, group in enumerate(result.groups, start=1):
        group_refs = group.member_refs + ([group.base_ref] if group.base_ref else [])
        approve = "n" if broken_refs & set(group_refs) else "y"
        if group.base_ref:
            review.append(review_row(by_ref.get(group.base_ref), approve, number, "base"))
        else:
            review.append({"approve": approve, "group": number, "role": "new_base",
                           "new_name_cs": group.new_base_name_cs, "new_name_en": group.new_base_name_en})
        review += [review_row(by_ref.get(ref), approve, number, "member") for ref in group.member_refs]

    for ref in result.hide_refs:
        row = by_ref.get(ref)
        used = row is not None and row["total_uses"] > 0
        review.append(review_row(row, "n" if used or ref in broken_refs else "y", "", "hide",
                                 "used, stays visible" if used else ""))

    with open(REVIEW_FILE, "w", encoding="utf-8", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=REVIEW_COLUMNS, extrasaction="ignore")
        writer.writeheader()
        writer.writerows(review)

    members = sum(len(g.member_refs) for g in result.groups)
    new_bases = sum(1 for g in result.groups if not g.base_ref)
    print(f"{len(result.groups)} groups ({new_bases} new bases), {members} ingredients become products, "
          f"{len(result.hide_refs)} to hide -> {REVIEW_FILE}")


def review_row(row: dict | None, approve: str, group, role: str, note: str = "") -> dict:
    if row is None:
        return {"approve": "n", "group": group, "role": role, "note": "unknown ref"}
    return {**{k: row[k] for k in ("ref", "id", "name_cs", "name_en", "total_uses", "detail_flags")},
            "approve": approve, "group": group, "role": role, "note": note}


def sql_text(value: str) -> str:
    return "'" + value.replace("'", "''") + "'"


def sql_uuid_list(ids: list[str]) -> str:
    return ", ".join(f"'{i}'" for i in ids)


def to_float(value: str) -> float | None:
    return float(value) if value not in ("", None) else None


def common_flag(rows: list[dict], flag: str) -> str:
    values = {r[flag] for r in rows}
    if values == {"t"}:
        return "true"
    if values == {"f"}:
        return "false"
    return "NULL"


def new_base_sql(base_id: str, name_cs: str, name_en: str, members: list[dict], user_id: str) -> list[str]:
    nutrition = {}
    for nutrient in NUTRIENTS:
        values = [v for v in (to_float(m[nutrient]) for m in members) if v is not None]
        nutrition[nutrient] = round(statistics.median(values), 3) if values else 0
    unit = Counter(m["default_unit"] for m in members).most_common(1)[0][0]
    category = Counter(m["shopping_category"] for m in members if m["shopping_category"]).most_common(1)
    category_sql = (f"(SELECT id FROM shopping_categories WHERE code = {sql_text(category[0][0])})"
                    if category else "(SELECT id FROM shopping_categories WHERE code = 'UNCATEGORIZED')")
    unit_source = max(members, key=lambda m: (int(m["unit_count"] or 0), m["total_uses"]))

    columns = ["id", "names", "type", "source", "user_id", "default_unit_id", "shopping_category_id",
               "is_approved", "checked", "image_url", *NUTRIENTS, *FLAGS]
    values = [
        f"'{base_id}'",
        f"jsonb_build_object('cs', {sql_text(name_cs)}, 'en', {sql_text(name_en)})",
        "0", "1", f"'{user_id}'",
        f"(SELECT id FROM units WHERE code = {sql_text(unit)})",
        category_sql,
        "true", "false", "'default_ingredient.png'",
        *(str(nutrition[n]) for n in NUTRIENTS),
        *(common_flag(members, f) for f in FLAGS),
    ]
    return [
        f"INSERT INTO ingredients ({', '.join(columns)})\nVALUES ({', '.join(values)});",
        f"INSERT INTO ingredient_units (unit_id, ingredient_id, amount_in_grams)\n"
        f"SELECT unit_id, '{base_id}', amount_in_grams FROM ingredient_units WHERE ingredient_id = '{unit_source['id']}';",
    ]


def apply(args):
    export = {r["id"]: r for r in read_export()}
    with open(REVIEW_FILE, encoding="utf-8") as f:
        approved = [r for r in csv.DictReader(f) if r["approve"].strip().lower() == "y"]

    groups = defaultdict(list)
    for row in approved:
        if row["role"] != "hide":
            groups[row["group"]].append(row)

    statements = ["BEGIN;"]
    summary = Counter()
    for number, rows in groups.items():
        bases = [r for r in rows if r["role"] in ("base", "new_base")]
        member_ids = [r["id"] for r in rows if r["role"] == "member" and r["id"] in export]
        if len(bases) != 1 or not member_ids:
            print(f"Skipping group {number}: needs exactly one base and at least one member")
            continue
        base = bases[0]

        if base["role"] == "new_base":
            if not (base["new_name_cs"] and base["new_name_en"]):
                print(f"Skipping group {number}: new base without both names")
                continue
            base_id = str(uuid.uuid4())
            statements.append(f"\n-- {number}: {base['new_name_cs']}")
            statements += new_base_sql(base_id, base["new_name_cs"], base["new_name_en"],
                                       [export[i] for i in member_ids], args.user_id)
            summary["new bases"] += 1
        else:
            base_id = base["id"]
            statements.append(f"\n-- {number}: {base['name_cs']}")
            if base["new_name_cs"] and base["new_name_en"]:
                statements.append(
                    f"UPDATE ingredients SET names = names || jsonb_build_object('cs', {sql_text(base['new_name_cs'])}, "
                    f"'en', {sql_text(base['new_name_en'])})\nWHERE id = '{base_id}';")
                summary["renamed bases"] += 1

        statements.append(f"UPDATE ingredients SET type = 1, base_ingredient_id = '{base_id}'\n"
                          f"WHERE id IN ({sql_uuid_list(member_ids)});")
        statements.append(f"UPDATE ingredients SET base_ingredient_id = '{base_id}'\n"
                          f"WHERE base_ingredient_id IN ({sql_uuid_list(member_ids)});")
        summary["groups"] += 1
        summary["products"] += len(member_ids)

    hide_ids = [r["id"] for r in approved if r["role"] == "hide" and r["id"] in export]
    if hide_ids:
        statements.append(
            f"\nUPDATE ingredients i SET is_approved = false\n"
            f"WHERE i.id IN ({sql_uuid_list(hide_ids)})\n"
            f"  AND NOT EXISTS (SELECT 1 FROM recipe_ingredients r WHERE r.ingredient_id = i.id)\n"
            f"  AND NOT EXISTS (SELECT 1 FROM meal_plan_ingredients m WHERE m.ingredient_id = i.id)\n"
            f"  AND NOT EXISTS (SELECT 1 FROM inventory_items v WHERE v.ingredient_id = i.id);")
        summary["hidden"] = len(hide_ids)

    statements.append("\nCOMMIT;")
    APPLY_FILE.write_text("\n".join(statements) + "\n", encoding="utf-8")
    print(", ".join(f"{k}: {v}" for k, v in summary.items()) + f" -> {APPLY_FILE}")


def rename(args):
    rows = [r for r in read_export() if r.get("is_approved", "t") == "t"]
    by_ref = {r["ref"]: r for r in rows}

    items = []
    batches = [rows[i:i + args.batch_size] for i in range(0, len(rows), args.batch_size)]
    for number, batch in enumerate(batches, start=1):
        listing = "\n".join(f"{r['ref']}|{r['name_cs']}|{r['name_en']}" for r in batch)
        print(f"Batch {number}/{len(batches)}: {len(batch)} ingredients -> {args.provider}")
        result = generate(RENAME_PROMPT.format(ingredients=listing), RenameResult, args.provider, args.model,
                          max_tokens=args.max_tokens)
        items += result.items

    renamed = {item.ref: item for item in items if item.ref in by_ref}
    final_names = Counter((renamed[r].name_cs if r in renamed else by_ref[r]["name_cs"]).strip().lower()
                          for r in by_ref)
    seen = Counter(item.ref for item in items)

    review = []
    for item in items:
        row = by_ref.get(item.ref)
        if row is not None and item.name_cs == row["name_cs"] and item.name_en == row["name_en"]:
            continue
        note = ""
        if row is None:
            note = "unknown ref"
        elif seen[item.ref] > 1:
            note = "ref returned more than once"
        elif final_names[item.name_cs.strip().lower()] > 1:
            note = "name collides with another ingredient"
        review.append({
            "approve": "n" if note else "y",
            "ref": item.ref,
            "id": row["id"] if row else "",
            "old_cs": row["name_cs"] if row else "",
            "old_en": row["name_en"] if row else "",
            "new_cs": item.name_cs,
            "new_en": item.name_en,
            "note": note,
        })

    with open(RENAME_FILE, "w", encoding="utf-8", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=RENAME_COLUMNS)
        writer.writeheader()
        writer.writerows(review)
    flagged = sum(1 for r in review if r["approve"] == "n")
    print(f"{len(review)} renames ({flagged} need a look) -> {RENAME_FILE}")


def rename_apply(args):
    with open(RENAME_FILE, encoding="utf-8") as f:
        approved = [r for r in csv.DictReader(f) if r["approve"].strip().lower() == "y" and r["id"]]

    statements = ["BEGIN;"]
    for row in approved:
        values = [f"'cs', {sql_text(row['new_cs'])}", f"'en', {sql_text(row['new_en'])}"]
        if row["old_cs"] and row["old_cs"] != row["new_cs"]:
            values.append(f"'cs_alt', {sql_text(row['old_cs'])}")
        statements.append(f"UPDATE ingredients SET names = names || jsonb_build_object({', '.join(values)})"
                          f" WHERE id = '{row['id']}';")
    statements.append("COMMIT;")
    RENAME_SQL_FILE.write_text("\n".join(statements) + "\n", encoding="utf-8")
    print(f"{len(approved)} renames -> {RENAME_SQL_FILE}")


def main():
    parser = argparse.ArgumentParser(description="Consolidate the generic ingredient catalogue")
    sub = parser.add_subparsers(dest="command", required=True)

    p = sub.add_parser("propose", help="Ask the AI for groups and write review.csv")
    p.add_argument("--provider", choices=["gemini", "claude"], default="gemini")
    p.add_argument("--model")
    p.add_argument("--max-tokens", type=int, default=32000)
    p.set_defaults(func=propose)

    a = sub.add_parser("apply", help="Turn the approved review.csv into apply.sql")
    a.add_argument("--user-id", required=True, help="Owner of newly created base ingredients")
    a.set_defaults(func=apply)

    r = sub.add_parser("rename", help="Ask the AI for natural names and write rename.csv")
    r.add_argument("--provider", choices=["gemini", "claude"], default="gemini")
    r.add_argument("--model")
    r.add_argument("--max-tokens", type=int, default=32000)
    r.add_argument("--batch-size", type=int, default=100)
    r.set_defaults(func=rename)

    ra = sub.add_parser("rename-apply", help="Turn the approved rename.csv into rename.sql")
    ra.set_defaults(func=rename_apply)

    args = parser.parse_args()
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    args.func(args)


if __name__ == "__main__":
    main()

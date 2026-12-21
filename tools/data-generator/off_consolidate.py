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

New base ingredients proposed by off_enrich.py (synonyms, duplicates of the catalogue).
Run when no batch job is waiting to be collected; it can be repeated after more products are enriched.

    1. python off_consolidate.py new-propose
    2. edit data/enrich/new_bases_review.csv (approve = y/n, action, target_ref, final names)
    3. python off_consolidate.py new-apply
"""

import argparse
import csv
import json
import re
import statistics
import time
import unicodedata
import uuid
from collections import Counter, defaultdict
from enum import Enum
from pathlib import Path

from pydantic import BaseModel

import off_enrich as enrich
from ai_client import generate, usage_summary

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


NEW_REVIEW_FILE = enrich.DATA_DIR / "new_bases_review.csv"
NEW_PROPOSAL_FILE = enrich.DATA_DIR / "new_bases_proposal.json"
ALIASES_FILE = enrich.DATA_DIR / "base_aliases.json"
NEW_CHUNK_SIZE = 120
NEW_MIN_CHUNK = 25
NEW_NUTRIENTS = ["calories", "fats", "sugars", "proteins"]
NEW_REVIEW_COLUMNS = ["approve", "cluster", "action", "ref", "name_cs", "products", "target_ref", "target_name",
                      "final_name_cs", "final_name_en", "nutrition", "target_nutrition", "note", "examples"]


class NewBaseAction(str, Enum):
    KEEP = "keep"
    EXISTING = "existing"
    MERGE = "merge"


class NewBaseDecision(BaseModel):
    ref: str
    action: NewBaseAction
    target_ref: str | None
    name_cs: str | None
    name_en: str | None


class NewBaseResult(BaseModel):
    items: list[NewBaseDecision]


NEW_PROMPT = """You review new base ingredients of a Czech recipe and meal planning app.
They were proposed while branded food products were mapped to base ingredients.
A base ingredient is the generic food that a recipe or a shopping list names; branded products are linked to it.

EXISTING BASE INGREDIENTS (ref|czech name|kcal/fat/sugar/protein per 100 g):
{bases}

NEW BASE INGREDIENTS TO REVIEW (ref|czech name|products|median kcal/fat/sugar/protein|product types):
{new_bases}

For every new base to review return exactly one item with the same ref:
- action "existing", target_ref = a ref from EXISTING: it is the same food as that existing base.
- action "merge", target_ref = another ref from NEW BASE INGREDIENTS TO REVIEW: it is the same food,
  the target is the better name. The target itself must be "keep".
- action "keep": it stays a base ingredient. name_cs / name_en = its final name.
For "existing" and "merge" leave name_cs and name_en empty.

RULES
1. Same food = a cook accepts one for the other in a recipe and a shopper buys either:
   synonyms ("Ovesné mléko" = "Ovesný nápoj"), word order, needless detail of shape, flavour or filling
   among ready products ("Plněné oplatky s lískovými oříšky" -> "Plněné oplatky").
2. Keep apart what differs in use or clearly in nutrition: flavoured vs plain ("Ochucený ovesný nápoj" is not
   "Ovesný nápoj"), sweetened vs unsweetened, light vs regular, canned or cooked vs dried, pickled vs fresh,
   different plant, animal or dish type.
3. Prefer an existing base when it is the same food. A related but different food is not the same food.
4. Final names: Czech, generic, natural word order, sentence case, no brands. name_en: natural English name.
"""


def format_nutrition(values: dict) -> str:
    return "/".join("?" if values.get(n) is None else f"{float(values[n]):g}" for n in NEW_NUTRIENTS)


def head_word(name: str) -> str:
    text = unicodedata.normalize("NFKD", name.lower())
    words = re.findall(r"[a-z0-9]+", "".join(c for c in text if not unicodedata.combining(c)))
    return words[-1] if words else ""


def load_aliases() -> dict[str, dict]:
    if ALIASES_FILE.exists():
        return json.loads(ALIASES_FILE.read_text(encoding="utf-8"))
    return {}


def pending_batch_jobs() -> list[str]:
    return [job["name"] for job in enrich.load_batch_jobs() if not job.get("collected")]


def new_base_members() -> dict[str, list[dict]]:
    products = {p["barcode"]: p for p in enrich.load_off_products()}
    members = defaultdict(list)
    with open(enrich.RESULT_FILE, encoding="utf-8") as f:
        for line in f:
            record = json.loads(line)
            if record["base"]["type"] == "new" and record["base"].get("new_name_cs"):
                key = record["base"]["new_name_cs"].strip().lower()
                members[key].append({**products.get(record["barcode"], {}), "record": record})
    return members


def median_nutrition(members: list[dict]) -> dict:
    result = {}
    for nutrient in NEW_NUTRIENTS:
        values = [m[nutrient] for m in members if m.get(nutrient) is not None]
        result[nutrient] = round(statistics.median(values), 2) if values else None
    return result


def new_base_stats(new_bases: dict[str, dict], members: dict[str, list[dict]]) -> dict[str, dict]:
    stats = {}
    for key, entry in new_bases.items():
        group = members.get(key, [])
        types = Counter(m["record"].get("product_type_cs") for m in group if m["record"].get("product_type_cs"))
        examples = Counter(m["record"].get("name_cs") for m in group if m["record"].get("name_cs"))
        category = Counter(m["record"].get("shopping_category") for m in group).most_common(1)
        stats[entry["ref"]] = {
            "key": key, "entry": entry, "count": len(group),
            "nutrition": median_nutrition(group),
            "types": [t for t, _ in types.most_common(3)],
            "examples": [e for e, _ in examples.most_common(3)],
            "category": category[0][0] if category else "OTHER",
        }
    return stats


def new_chunks(stats: dict[str, dict]) -> list[list[str]]:
    by_category = defaultdict(list)
    for ref, item in stats.items():
        by_category[item["category"]].append(ref)
    chunks, small = [], []
    for refs in by_category.values():
        refs.sort(key=lambda r: (head_word(stats[r]["entry"]["name_cs"]), stats[r]["entry"]["name_cs"].lower()))
        if len(refs) < NEW_MIN_CHUNK:
            small += refs
            continue
        parts = -(-len(refs) // NEW_CHUNK_SIZE)
        size = -(-len(refs) // parts)
        chunks += [refs[i:i + size] for i in range(0, len(refs), size)]
    if small:
        small.sort(key=lambda r: (head_word(stats[r]["entry"]["name_cs"]), stats[r]["entry"]["name_cs"].lower()))
        chunks += [small[i:i + NEW_CHUNK_SIZE] for i in range(0, len(small), NEW_CHUNK_SIZE)]
    return chunks


def ask_new_chunk(refs: list[str], stats: dict, base_lines: str, args) -> dict[str, NewBaseDecision]:
    lines = "\n".join(
        f"{r}|{stats[r]['entry']['name_cs']}|{stats[r]['count']}|{format_nutrition(stats[r]['nutrition'])}|"
        f"{', '.join(stats[r]['types'])}" for r in refs)
    prompt = NEW_PROMPT.format(bases=base_lines, new_bases=lines)
    for attempt in range(enrich.MAX_RETRIES + 1):
        try:
            result = generate(prompt, NewBaseResult, "gemini", args.model, max_tokens=args.max_tokens,
                              effort=args.effort)
            return {item.ref: item for item in result.items if item.ref in refs}
        except Exception as error:
            if attempt == enrich.MAX_RETRIES:
                raise
            wait = enrich.RETRY_WAIT_SECONDS[min(attempt, len(enrich.RETRY_WAIT_SECONDS) - 1)]
            print(f"  {type(error).__name__}: {str(error)[:150]} -> retry in {wait} s")
            time.sleep(wait)
    return {}


def resolve_decisions(decisions: dict[str, dict], targets: set[str]) -> dict[str, tuple[str, str]]:
    resolved = {}

    def resolve(ref: str, seen: set[str]) -> tuple[str, str]:
        if ref in resolved:
            return resolved[ref]
        decision = decisions[ref]
        target = decision.get("target_ref")
        if decision["action"] == "existing" and target in targets:
            result = ("existing", target)
        elif decision["action"] == "merge" and target in decisions and target not in seen:
            result = resolve(target, seen | {ref})
        else:
            result = ("new", ref)
        resolved[ref] = result
        return result

    for ref in decisions:
        resolve(ref, set())
    return resolved


def new_propose(args):
    pending = pending_batch_jobs()
    if pending:
        raise SystemExit(f"Collect the batch jobs first: {', '.join(pending)}")

    bases = enrich.load_bases()
    new_bases = enrich.load_new_bases()
    all_stats = new_base_stats(new_bases, new_base_members())
    accepted_stats = {r: i for r, i in all_stats.items() if i["entry"].get("reviewed")}
    stats = {r: i for r, i in all_stats.items() if not i["entry"].get("reviewed")}
    ref_by_id = {row["id"]: ref for ref, row in bases.items()}
    ref_by_id.update({i["entry"]["id"]: r for r, i in accepted_stats.items()})

    aliases = load_aliases()
    automatic = {}
    for ref, item in list(stats.items()):
        alias_ref = ref_by_id.get(aliases.get(item["key"], {}).get("id"))
        if alias_ref:
            automatic[ref] = {"action": "existing", "target_ref": alias_ref, "name_cs": None, "name_en": None,
                              "note": "known alias"}
            del stats[ref]

    targets = {ref: {"name_cs": row["name_cs"], "nutrition": {n: enrich.to_float(row.get(n)) for n in NEW_NUTRIENTS}}
               for ref, row in bases.items()}
    targets.update({ref: {"name_cs": item["entry"]["name_cs"], "nutrition": item["nutrition"]}
                    for ref, item in accepted_stats.items()})
    base_lines = "\n".join(f"{ref}|{t['name_cs']}|{format_nutrition(t['nutrition'])}" for ref, t in targets.items())

    chunks = new_chunks(stats)
    print(f"{len(stats)} new bases to review in {len(chunks)} requests, {len(automatic)} known aliases, "
          f"{len(targets)} existing targets ({len(accepted_stats)} accepted new bases)")
    if args.dry_run:
        prompt_tokens = len(base_lines) // 3 + 400
        print(f"About {len(chunks) * prompt_tokens + len(stats) * 30:,} input tokens")
        return

    decisions = dict(automatic)
    for number, refs in enumerate(chunks, start=1):
        print(f"[{number}/{len(chunks)}] {len(refs)} new bases ({stats[refs[0]]['category']})")
        answer = ask_new_chunk(refs, stats, base_lines, args)
        for ref in refs:
            item = answer.get(ref)
            if item is None:
                decisions[ref] = {"action": "keep", "target_ref": None, "name_cs": None, "name_en": None,
                                  "note": "missing in answer"}
                continue
            decision = item.model_dump(mode="json")
            if decision["action"] == "existing" and decision["target_ref"] not in targets:
                decision.update(action="keep", note=f"unknown target {decision['target_ref']}")
            elif decision["action"] == "merge" and decision["target_ref"] not in refs:
                decision.update(action="keep", note=f"merge target {decision['target_ref']} not in this request")
            decisions[ref] = decision
    NEW_PROPOSAL_FILE.write_text(json.dumps(decisions, ensure_ascii=False, indent=1), encoding="utf-8")

    write_new_review(decisions, all_stats, targets)
    print(usage_summary())


def write_new_review(decisions: dict[str, dict], stats: dict[str, dict], targets: dict[str, dict]):
    resolved = resolve_decisions(decisions, set(targets))
    final_names = {}
    for ref, decision in decisions.items():
        if resolved[ref] == ("new", ref):
            final_names[ref] = (decision.get("name_cs") or stats[ref]["entry"]["name_cs"],
                                decision.get("name_en") or stats[ref]["entry"]["name_en"])
    duplicate_names = Counter(enrich.normalize_name(n[0]) for n in final_names.values())

    rows = []
    for ref, decision in decisions.items():
        item = stats[ref]
        kind, target = resolved[ref]
        notes = [decision["note"]] if decision.get("note") else []
        if kind == "existing":
            target_name, target_nutrition = targets[target]["name_cs"], targets[target]["nutrition"]
            cluster = f"{target} {target_name}"
        else:
            target_name, target_nutrition = final_names[target][0], stats[target]["nutrition"]
            cluster = f"{target} {target_name}"
            if target == ref and duplicate_names[enrich.normalize_name(target_name)] > 1:
                notes.append("same final name as another new base, merged on apply")
        mismatch = None if target == ref else enrich.nutrition_mismatch(item["nutrition"], target_nutrition)
        if mismatch:
            notes.append(f"CHECK nutrition {mismatch}")
        names = final_names.get(ref, ("", ""))
        rows.append({
            "approve": "n" if mismatch else "y", "cluster": cluster, "action": decision["action"], "ref": ref,
            "name_cs": item["entry"]["name_cs"], "products": item["count"],
            "target_ref": "" if target == ref else target, "target_name": "" if target == ref else target_name,
            "final_name_cs": names[0], "final_name_en": names[1],
            "nutrition": format_nutrition(item["nutrition"]),
            "target_nutrition": "" if target == ref else format_nutrition(target_nutrition),
            "note": "; ".join(notes), "examples": " | ".join(item["examples"]),
        })
    rows.sort(key=lambda r: (r["cluster"].split(" ", 1)[1].lower(), r["target_ref"] != "", r["name_cs"].lower()))
    with open(NEW_REVIEW_FILE, "w", encoding="utf-8", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=NEW_REVIEW_COLUMNS)
        writer.writeheader()
        writer.writerows(rows)

    actions = Counter(kind for kind, _ in resolved.values())
    keeps = sum(1 for ref, value in resolved.items() if value == ("new", ref))
    flagged = sum(1 for r in rows if r["approve"] == "n")
    print(f"{actions['existing']} to existing bases, {len(decisions) - actions['existing'] - keeps} merged, "
          f"{keeps} kept, {flagged} marked approve=n -> {NEW_REVIEW_FILE}")


def new_apply(args):
    pending = pending_batch_jobs()
    if pending:
        raise SystemExit(f"Collect the batch jobs first: {', '.join(pending)}")

    bases = enrich.load_bases()
    new_bases = enrich.load_new_bases()
    aliases = load_aliases()
    by_ref = {e["ref"]: (k, e) for k, e in new_bases.items()}
    accepted_refs = {e["ref"] for e in new_bases.values() if e.get("reviewed")}

    with open(NEW_REVIEW_FILE, encoding="utf-8") as f:
        rows = {r["ref"]: r for r in csv.DictReader(f)}
    unknown = [ref for ref in rows if ref not in by_ref or ref in accepted_refs]
    if unknown:
        raise SystemExit(f"Review rows do not match new_bases.json (rerun new-propose): {', '.join(unknown[:10])}")

    decisions = {}
    for ref, row in rows.items():
        if row["approve"].strip().lower() == "y":
            decisions[ref] = {"action": row["action"].strip(), "target_ref": row["target_ref"].strip() or None}
        else:
            decisions[ref] = {"action": "keep", "target_ref": None}
    targets = set(bases) | accepted_refs
    resolved = resolve_decisions(decisions, targets)

    canonical: dict[str, dict] = {}
    for key, entry in new_bases.items():
        if entry.get("reviewed"):
            canonical[enrich.normalize_name(entry["name_cs"])] = {**entry, "aliases": list(entry.get("aliases", []))}
    destination = {}
    for ref, (kind, target) in resolved.items():
        key, entry = by_ref[ref]
        if kind == "existing" and target in bases:
            destination[key] = {"type": "existing", "ref": target, "id": bases[target]["id"],
                                "name_cs": bases[target]["name_cs"]}
            continue
        if kind == "existing":
            target_entry = by_ref[target][1]
            canonical_key = enrich.normalize_name(target_entry["name_cs"])
        else:
            row = rows[target]
            if decisions[target]["action"] == "keep" and row["approve"].strip().lower() == "y":
                name_cs = row["final_name_cs"].strip() or by_ref[target][1]["name_cs"]
                name_en = row["final_name_en"].strip() or by_ref[target][1]["name_en"]
            else:
                name_cs, name_en = by_ref[target][1]["name_cs"], by_ref[target][1]["name_en"]
            canonical_key = enrich.normalize_name(name_cs)
            canonical.setdefault(canonical_key, {"name_cs": name_cs, "name_en": name_en, "id": str(uuid.uuid4()),
                                                 "reviewed": True, "aliases": []})
        target_entry = canonical[canonical_key]
        if key != target_entry["name_cs"].lower() and key not in target_entry["aliases"]:
            target_entry["aliases"].append(key)
        destination[key] = {"type": "new", "canonical": canonical_key}

    for canonical_key, entry in canonical.items():
        for name in [entry["name_cs"].lower(), *entry["aliases"]]:
            destination.setdefault(name, {"type": "new", "canonical": canonical_key})

    records, counts = [], Counter()
    with open(enrich.RESULT_FILE, encoding="utf-8") as f:
        for line in f:
            record = json.loads(line)
            base = record["base"]
            if base["type"] == "new" and base.get("new_name_cs"):
                target = destination.get(base["new_name_cs"].strip().lower())
                if target is None:
                    counts["unknown new base"] += 1
                elif target["type"] == "existing":
                    base.update(type="existing", ref=target["ref"], id=target["id"], name_cs=target["name_cs"],
                                merged_from=base["new_name_cs"], new_name_cs=None, new_name_en=None)
                    counts["to existing"] += 1
                else:
                    entry = canonical[target["canonical"]]
                    if base["new_name_cs"] != entry["name_cs"]:
                        counts["renamed or merged"] += 1
                    base.update(new_name_cs=entry["name_cs"], new_name_en=entry["name_en"], id=entry["id"], ref=None)
            records.append(record)

    off = {p["barcode"]: p for p in enrich.load_off_products()}
    for record in records:
        if record["base"]["type"] == "existing" and record["base"].get("merged_from"):
            base_row = bases.get(record["base"]["ref"])
            product = off.get(record["barcode"])
            if base_row and product:
                record["nutrition_mismatch"] = enrich.nutrition_mismatch(product, base_row)

    product_counts = Counter(r["base"]["id"] for r in records if r["base"]["type"] == "new" and r["base"].get("id"))
    result = {}
    for number, entry in enumerate(sorted(canonical.values(), key=lambda e: e["name_cs"].lower()), start=1):
        entry.update(ref=f"N{number:03d}", products=product_counts.get(entry["id"], 0))
        if entry["products"]:
            result[entry["name_cs"].lower()] = entry
    for key, target in destination.items():
        if target["type"] == "existing":
            aliases[key] = {"type": "existing", "id": target["id"]}
        elif key != canonical[target["canonical"]]["name_cs"].lower():
            aliases[key] = {"type": "new", "id": canonical[target["canonical"]]["id"]}

    stamp = time.strftime("%Y%m%d_%H%M%S")
    backup = enrich.DATA_DIR / f"enriched.before_new_apply_{stamp}.jsonl"
    enrich.RESULT_FILE.replace(backup)
    enrich.NEW_BASES_FILE.replace(enrich.DATA_DIR / f"new_bases.before_new_apply_{stamp}.json")
    with open(enrich.RESULT_FILE, "w", encoding="utf-8") as f:
        f.writelines(json.dumps(r, ensure_ascii=False) + "\n" for r in records)
    enrich.save_new_bases(result)
    ALIASES_FILE.write_text(json.dumps(aliases, ensure_ascii=False, indent=1), encoding="utf-8")

    mismatches = sum(1 for r in records if r["base"].get("merged_from") and r.get("nutrition_mismatch"))
    print(f"{len(new_bases)} new bases -> {len(result)} accepted, {sum(1 for t in destination.values() if t['type'] == 'existing')} "
          f"merged into existing bases")
    print(", ".join(f"{k}: {v}" for k, v in counts.items()) + f"; {mismatches} moved products with nutrition mismatch")
    print(f"Backup: {backup.name}")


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

    np = sub.add_parser("new-propose", help="Review new bases from off_enrich.py and write new_bases_review.csv")
    np.add_argument("--model", default="gemini-3.8-flash")
    np.add_argument("--effort", choices=["low", "medium", "high"], default="low")
    np.add_argument("--max-tokens", type=int, default=32000)
    np.add_argument("--dry-run", action="store_true")
    np.set_defaults(func=new_propose)

    na = sub.add_parser("new-apply", help="Apply new_bases_review.csv to enriched.jsonl and new_bases.json")
    na.set_defaults(func=new_apply)

    args = parser.parse_args()
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    args.func(args)


if __name__ == "__main__":
    main()

"""
Stage 3: map converted OFF products to base ingredients with AI.

The AI only adds what OFF does not have: Czech/English names, product kind, base ingredient,
shopping category, default unit, density, culinary units and missing dietary data.
Nothing is written to the API here; the import step merges this with off_ingredients.jsonl.

    psql "$PINULA_DB" -f sql/export_ingredients.sql > data/enrich/bases.csv

    python off_enrich.py pilot --seed 43 --tag v4 --models gemini38-v2=gemini/gemini-3.8-flash \
        haiku-v3=claude/claude-haiku-5-5 lite-v4=gemini/gemini-3.8-flash-lite
        # one result file per label (pilot_<label>_s43.json), saved labels are reused
    python off_enrich.py pilot-score --seed 43 --tag v4
        # verdict column: labels that are right (comma separated), "=" all right, "none" all wrong
    python off_enrich.py run --only-scanned --effort high --models \
        gemini38=gemini/gemini-3.8-flash gemini36=gemini/gemini-3.6-flash
        # resumable; switches model on quota (until tomorrow) or overload (10 min); --tier paid = no daily limit

    python off_enrich.py batch-submit --only-scanned --effort medium --budget 4   # paid tier, 50 % cheaper
    python off_enrich.py batch-status
    python off_enrich.py batch-collect
    python off_enrich.py batch-submit --reviews --effort medium
"""

import argparse
import csv
import json
import random
import signal
from datetime import datetime
from zoneinfo import ZoneInfo
import re
import unicodedata
from difflib import SequenceMatcher
import time
from collections import Counter, defaultdict
from enum import Enum
from pathlib import Path
from typing import Literal

from pydantic import BaseModel

import ai_client
from ai_client import generate

OFF_FILE = Path("data/off/off_ingredients.jsonl")
DATA_DIR = Path("data/enrich")
BASES_FILE = DATA_DIR / "bases.csv"
RESULT_FILE = DATA_DIR / "enriched.jsonl"
NEW_BASES_FILE = DATA_DIR / "new_bases.json"
FAILED_FILE = DATA_DIR / "failed_barcodes.txt"
PILOT_SAMPLE_FILE = DATA_DIR / "pilot_sample.json"
PILOT_COMPARE_FILE = DATA_DIR / "pilot_compare.csv"

ENRICH_MODELS = {
    "gemini": "gemini-3.5-flash-lite",
    "claude": "claude-haiku-5-5",
}
MAX_RETRIES = 3
RETRY_WAIT_SECONDS = [30, 60, 120]
INGREDIENTS_TEXT_LIMIT = 300


class ProductKind(str, Enum):
    COOKING_INGREDIENT = "cooking_ingredient"
    READY_PRODUCT = "ready_product"
    SUPPLEMENT = "supplement"
    NOT_FOOD = "not_food"


class BaseMatchType(str, Enum):
    EXISTING = "existing"
    NEW = "new"
    NONE = "none"


class Confidence(str, Enum):
    HIGH = "high"
    MEDIUM = "medium"
    LOW = "low"


class ShoppingCategory(str, Enum):
    PRODUCE = "PRODUCE"
    BAKERY = "BAKERY"
    DAIRY = "DAIRY"
    MEAT = "MEAT"
    SEAFOOD = "SEAFOOD"
    CHILLED = "CHILLED"
    FROZEN = "FROZEN"
    PANTRY = "PANTRY"
    SPICES_OILS = "SPICES_OILS"
    BAKING = "BAKING"
    SNACKS = "SNACKS"
    BEVERAGES = "BEVERAGES"
    OTHER = "OTHER"


class CulinaryUnit(str, Enum):
    PIECE = "piece"
    SLICE = "slice"
    CLOVE = "clove"
    TBSP = "tbsp"
    TSP = "tsp"
    CUP = "cup"
    GLASS = "glass"
    PINCH = "pinch"
    SCOOP = "scoop"


class Allergen(str, Enum):
    GLUTEN = "gluten"
    CRUSTACEANS = "crustaceans"
    EGGS = "eggs"
    FISH = "fish"
    PEANUTS = "peanuts"
    SOYBEANS = "soybeans"
    MILK = "milk"
    NUTS = "nuts"
    CELERY = "celery"
    MUSTARD = "mustard"
    SESAME = "sesame-seeds"
    SULPHITES = "sulphur-dioxide-and-sulphites"
    LUPIN = "lupin"
    MOLLUSCS = "molluscs"


class Flag(str, Enum):
    YES = "yes"
    NO = "no"
    UNKNOWN = "unknown"


class UnitAmount(BaseModel):
    unit: CulinaryUnit
    grams: float


class BaseMatch(BaseModel):
    type: BaseMatchType
    ref: str | None = None
    new_name_cs: str | None = None
    new_name_en: str | None = None
    confidence: Confidence


class EnrichedProduct(BaseModel):
    barcode: str
    name_cs: str
    name_en: str
    kind: ProductKind
    product_type_cs: str
    base: BaseMatch
    shopping_category: ShoppingCategory
    default_unit: Literal["g", "ml", "piece"]
    density_g_per_ml: float | None = None
    units: list[UnitAmount]
    allergens: list[Allergen]
    is_vegan: Flag
    is_vegetarian: Flag
    is_gluten_free: Flag
    is_lactose_free: Flag


class EnrichedBatch(BaseModel):
    items: list[EnrichedProduct]


PROMPT = """You map grocery products sold in Czechia to generic base ingredients for a recipe app
and complete their dietary data.

BASE INGREDIENTS (ref|czech name|kcal per 100 g):
{bases}

NEW BASES PROPOSED IN EARLIER BATCHES (ref|czech name):
{new_bases}

STEPS FOR EVERY PRODUCT
1. kind - how the product is mostly used:
   - cooking_ingredient: bought to cook or bake with (flour, milk, oil, raw meat, plain vegetables, butter)
   - ready_product: eaten or drunk without preparation (yoghurts incl. high-protein ones, cereals,
     sweets, snacks, drinks, spreads, sliced cheese, ready meals, instant soups, protein bars)
   - supplement: protein or other powders, capsules, tablets, shots and drinks sold as sports supplements
   - not_food
   Similar products must get the same kind.
2. product_type_cs: what the product generically is, in Czech, 1-4 words, without brand or package.
3. base: the base ingredient that is the SAME FOOD as product_type_cs.
   - type "existing" with a ref from BASE INGREDIENTS if that base is the same food. Use it even when
     the product only adds a processing or packaging word: canned tuna -> Tuňák, sterilised sweet corn
     -> Cukrová kukuřice, peeled almonds -> Mandle, camembert-style cheese -> Hermelín.
     Not when the processing changes the food: canned or cooked pulses are not dried pulses
     ("Sterilovaná cizrna" is not "Cizrna"), pickled vegetables are not fresh ones ("Sterilované okurky").
   - type "new" with a ref from NEW BASES if one of them is the same food.
   - otherwise type "new" with new_name_cs / new_name_en.
   - type "none" only for supplement and not_food.
   A related base is NOT the same food:
   - a ready product is not its raw material (jam is not currants, corn flakes are not corn flour,
     ready pudding is not pudding powder, fried lentil snack is not lentils)
   - another plant or animal is different (oat drink is not coconut drink, tempeh is not tofu)
   - a plant-based alternative is not the animal product and not another alternative
   - flavoured or sweetened is not plain (fruit yoghurt is not plain yoghurt)
   - filled is not plain (filled wafers are not wafers, filled chocolate is not chocolate)
   - Czech dairy types differ: cottage cheese is not quark (tvaroh), kyška is not quark,
     mayonnaise is not "majonézová omáčka", cream cheese 60 % is not cream cheese 30 %
   The base and the product should have similar nutrition. Compare with the kcal in the list.
4. How specific a new base is: the most specific type that a recipe or a shopping list tells apart
   and whose products have similar nutrition - not more.
   - plant-based alternatives by what they imitate: "Rostlinné nugetky", "Čočkový burger",
     "Rostlinná slanina" - not "Rostlinná alternativa masa"
   - ready meals and soups: the kind of dish in 1-3 words ("Kuřecí nudle", "Rajčatová polévka",
     "Luštěninová polévka", "Těstovinový salát", "Instantní nudle") - never the full recipe name
     and never only "Hotové jídlo" or "Hotová polévka"
   - flavoured products differ from plain ones, but the fruit or flavour is not named:
     "Ochucený skyr", "Ovocný jogurt", "Ovocné kefírové mléko", "Ovocný nektar", "Džem", "Zmrzlina",
     "Krém v prášku" - not "Jahodový skyr", "Mangový nektar", "Vanilkový krém v prášku"
   - mixed or various fillings: the generic product ("Koláč", "Plněné sušenky")
   - no fat %, origin, ripening or style words unless the catalogue already tells them apart
     ("Mozzarella", "Kakao", "Hořká čokoláda" - not "Mozzarella 16 % tuku", "Holandské kakao")
   - Czech, sentence case, 1-4 words, never a brand or a flavour combination
5. confidence: high = the base name describes product_type_cs exactly; medium = the base is a bit
   broader or narrower, or two bases could fit; low = unsure.
6. name_cs / name_en: product name without brand and package size, natural language.
7. default_unit: ml for drinks and liquids, piece for items used by the piece (eggs, rolls, fruit),
   otherwise g. density_g_per_ml only when default_unit is ml.
8. units (required): 1-3 kitchen units with grams per unit - piece for anything countable (fruit, eggs,
   bars, rolls, yoghurt cups), slice for bread, cheese, ham, tbsp / tsp for spreads, oils, sauces,
   powders, flakes, cup for grains and cereals. Empty only for drinks.
9. Dietary data (required for every product):
   - allergens: all of the 14 EU allergens the product contains, from the ingredients or from what the
     product type always contains (wafers and pasta contain gluten, cheese contains milk).
     An empty list means the product contains none.
   - is_vegan, is_vegetarian, is_gluten_free, is_lactose_free: yes / no / unknown.
     Decide from the ingredients and the product type; most products can be decided
     (milk products: vegan no, lactose free no unless labelled lactose free; wheat products: gluten free no;
     whey protein: vegetarian yes, vegan no). Use unknown only when the ingredients are missing and
     the product type does not tell.
   - values in "known" come from the label: return them unchanged.
   - keep the data consistent: a product with milk, eggs, fish, crustaceans or molluscs is not vegan.
10. A product with "review_note" was checked by code: follow the note.
11. Return exactly one item per input product with the same barcode.

PRODUCTS:
{products}
"""


def load_off_products() -> list[dict]:
    with open(OFF_FILE, encoding="utf-8") as f:
        return [json.loads(line) for line in f]


def load_bases() -> dict[str, dict]:
    with open(BASES_FILE, encoding="utf-8") as f:
        rows = [r for r in csv.DictReader(f) if r.get("is_approved", "t") == "t"]
    bases = {f"B{i:03d}": r for i, r in enumerate(rows, start=1)}
    for row in bases.values():
        row["normalized"] = normalize_name(row["name_cs"] or "")
    return bases


NUTRITION_LIMITS = {"calories": (0.4, 60), "fats": (0.25, 8), "sugars": (0.35, 10), "proteins": (0.3, 8)}
NUTRITION_FIELDS = {"calories": "calories", "fats": "fats", "sugars": "sugars", "proteins": "proteins"}


def to_float(value) -> float | None:
    try:
        return float(value) if value not in (None, "") else None
    except ValueError:
        return None


def nutrition_mismatch(product: dict, base: dict) -> str | None:
    problems = []
    for field, (relative, absolute) in NUTRITION_LIMITS.items():
        p, b = product.get(field), to_float(base.get(field))
        if p is None or b is None or (field == "sugars" and b == 0):
            continue
        diff = abs(p - b)
        if diff > absolute and (relative is None or diff > relative * max(p, b)):
            problems.append(f"{field} {b:g} vs product {p:g}")
    return ", ".join(problems) or None


PROCESSING_WORDS = {"loupany", "loupana", "loupane", "bio", "cerstvy", "cerstva", "cerstve"}
SIMILARITY_THRESHOLD = 0.9


def normalize_name(name: str) -> str:
    text = unicodedata.normalize("NFKD", name.lower())
    text = "".join(c for c in text if not unicodedata.combining(c))
    words = [w for w in re.findall(r"[a-z0-9]+", text) if w not in PROCESSING_WORDS]
    return " ".join(sorted(words))


def similar_base(name: str, bases: dict[str, dict]) -> str | None:
    target = normalize_name(name)
    if not target:
        return None
    best_ref, best_score = None, 0.0
    for ref, row in bases.items():
        score = SequenceMatcher(None, target, row["normalized"]).ratio()
        if score > best_score:
            best_ref, best_score = ref, score
    return best_ref if best_score >= SIMILARITY_THRESHOLD else None


def load_new_bases() -> dict[str, dict]:
    if NEW_BASES_FILE.exists():
        return json.loads(NEW_BASES_FILE.read_text(encoding="utf-8"))
    return {}


def save_new_bases(new_bases: dict[str, dict]):
    NEW_BASES_FILE.write_text(json.dumps(new_bases, ensure_ascii=False, indent=1), encoding="utf-8")


def product_input(item: dict, note: str | None = None) -> dict:
    ingredients = item["ingredients_texts"]
    text = ingredients.get("cs") or ingredients.get("en") or next(iter(ingredients.values()), "")
    known = {k: item[k] for k in ("is_vegan", "is_vegetarian", "is_gluten_free", "is_lactose_free")
             if item[k] is not None}
    if item["allergens"]:
        known["allergens"] = item["allergens"]
    return {
        "barcode": item["barcode"],
        "names": item["names"],
        "brand": item["brand"],
        "categories": item["categories_tags"][-3:],
        "ingredients": text[:INGREDIENTS_TEXT_LIMIT],
        "per100": {"kcal": item["calories"], "protein": item["proteins"], "fat": item["fats"],
                   "carbs": item["carbohydrates"]},
        "quantity": item["quantity_text"],
        "unit": item["default_unit_code"],
        "known": known,
        **({"review_note": note} if note else {}),
    }


def build_prompt(batch: list[dict], bases: dict[str, dict], new_bases: dict[str, dict],
                 notes: dict[str, str] | None = None) -> str:
    notes = notes or {}
    base_lines = "\n".join(f"{ref}|{row['name_cs']}|{to_float(row.get('calories')) or 0:g}"
                           for ref, row in bases.items())
    new_lines = "\n".join(f"{v['ref']}|{v['name_cs']}" for v in new_bases.values()) or "(none yet)"
    products = "\n".join(json.dumps(product_input(p, notes.get(p["barcode"])), ensure_ascii=False)
                         for p in batch)
    return PROMPT.format(bases=base_lines, new_bases=new_lines, products=products)


ANIMAL_ALLERGENS = {Allergen.MILK, Allergen.EGGS, Allergen.FISH, Allergen.CRUSTACEANS, Allergen.MOLLUSCS}
MEAT_ALLERGENS = {Allergen.FISH, Allergen.CRUSTACEANS, Allergen.MOLLUSCS}


def fix_dietary_consistency(item: EnrichedProduct):
    allergens = set(item.allergens)
    if allergens & ANIMAL_ALLERGENS:
        item.is_vegan = Flag.NO
    if allergens & MEAT_ALLERGENS:
        item.is_vegetarian = Flag.NO
    if Allergen.GLUTEN in allergens:
        item.is_gluten_free = Flag.NO
    if item.is_vegetarian == Flag.NO and item.is_vegan == Flag.YES:
        item.is_vegan = Flag.NO


def resolve_new_ref(item: EnrichedProduct, new_bases: dict[str, dict]):
    if item.base.type != BaseMatchType.NEW or not item.base.ref:
        return
    match = next((v for v in new_bases.values() if v["ref"] == item.base.ref), None)
    if match:
        item.base.new_name_cs, item.base.new_name_en = match["name_cs"], match["name_en"]
    item.base.ref = None


def validate(result: EnrichedBatch, batch: list[dict], bases: dict[str, dict],
             new_bases: dict[str, dict]) -> tuple[list[EnrichedProduct], list[str]]:
    expected = {p["barcode"] for p in batch}
    valid, errors = [], []
    seen = set()
    new_refs = {v["ref"] for v in new_bases.values()}
    for item in result.items:
        if item.base.type == BaseMatchType.EXISTING and item.base.ref in new_refs:
            item.base.type = BaseMatchType.NEW
        resolve_new_ref(item, new_bases)
        problem = None
        if item.barcode not in expected or item.barcode in seen:
            problem = "unexpected or duplicate barcode"
        elif item.base.type == BaseMatchType.EXISTING and item.base.ref not in bases:
            problem = f"unknown base ref {item.base.ref}"
        elif item.base.type == BaseMatchType.NEW and not (item.base.new_name_cs and item.base.new_name_en):
            problem = "new base without names"
        if problem:
            errors.append(f"{item.barcode}: {problem}")
            continue
        seen.add(item.barcode)
        if item.density_g_per_ml is not None and not 0.3 <= item.density_g_per_ml <= 2.0:
            item.density_g_per_ml = None
        item.units = [u for u in item.units if 0 < u.grams <= 2000]
        fix_dietary_consistency(item)
        valid.append(item)
    errors += [f"{b}: missing in response" for b in expected - seen]
    return valid, errors


class QuotaExceeded(Exception):
    pass


def is_quota_error(error: Exception) -> bool:
    text = str(error).lower()
    return "resource_exhausted" in text or ("429" in text and "quota" in text)


def ask(batch, bases, new_bases, provider, model, max_tokens, effort, notes=None) -> list[EnrichedProduct]:
    prompt = build_prompt(batch, bases, new_bases, notes)
    best: list[EnrichedProduct] = []
    for attempt in range(1, MAX_RETRIES + 1):
        try:
            result = generate(prompt, EnrichedBatch, provider, model, max_tokens=max_tokens, effort=effort)
        except Exception as error:
            if is_quota_error(error):
                raise QuotaExceeded(str(error)[:200]) from error
            wait = RETRY_WAIT_SECONDS[attempt - 1]
            print(f"  attempt {attempt} failed, waiting {wait} s: {str(error)[:200]}")
            time.sleep(wait)
            continue
        valid, errors = validate(result, batch, bases, new_bases)
        if len(valid) > len(best):
            best = valid
        if not errors:
            break
        print(f"  attempt {attempt}: {len(errors)} problems, e.g. {errors[0]}")
    return best


def review_notes(items, products, bases) -> dict[str, str]:
    notes = {}
    for item in items:
        if item.base.type == BaseMatchType.EXISTING:
            chosen = bases[item.base.ref]
            mismatch = nutrition_mismatch(products[item.barcode], chosen)
            if mismatch:
                notes[item.barcode] = (f"Base {item.base.ref} '{chosen['name_cs']}' was rejected, nutrition differs "
                                       f"({mismatch}). Choose another base that is the same food or propose a new one.")
                continue
        matching = similar_base(item.product_type_cs, bases)
        if matching and not (item.base.type == BaseMatchType.EXISTING and item.base.ref == matching):
            notes[item.barcode] = (f"product_type_cs '{item.product_type_cs}' matches existing base {matching} "
                                   f"'{bases[matching]['name_cs']}'. Use it unless it is a different food.")
            continue
        if item.base.type == BaseMatchType.NEW:
            duplicate = similar_base(item.base.new_name_cs, bases)
            if duplicate:
                notes[item.barcode] = (f"New base '{item.base.new_name_cs}' looks the same as existing base "
                                       f"{duplicate} '{bases[duplicate]['name_cs']}'. Use the existing one unless "
                                       f"it is a different food.")
    return notes


def use_existing_duplicate(item: EnrichedProduct, bases: dict[str, dict]):
    if item.base.type != BaseMatchType.NEW:
        return
    name = normalize_name(item.base.new_name_cs)
    ref = next((ref for ref, row in bases.items() if row["normalized"] == name), None)
    if ref:
        item.base = BaseMatch(type=BaseMatchType.EXISTING, ref=ref, confidence=Confidence.MEDIUM)


def check_nutrition(items, products, bases) -> dict[str, str]:
    mismatches = {}
    for item in items:
        if item.base.type == BaseMatchType.EXISTING:
            reason = nutrition_mismatch(products[item.barcode], bases[item.base.ref])
            if reason:
                mismatches[item.barcode] = reason
    return mismatches


def enrich_batch(batch, bases, new_bases, provider, model, max_tokens, effort) -> tuple[list[EnrichedProduct], dict[str, str]]:
    products = {p["barcode"]: p for p in batch}
    items = {i.barcode: i for i in ask(batch, bases, new_bases, provider, model, max_tokens, effort)}

    notes = review_notes(items.values(), products, bases)
    if notes:
        print(f"  {len(notes)} products to review, asking again")
        retry = ask([products[b] for b in notes], bases, new_bases, provider, model, max_tokens, effort, notes)
        for item in retry:
            items[item.barcode] = item
    for item in items.values():
        use_existing_duplicate(item, bases)
    return list(items.values()), check_nutrition(items.values(), products, bases)


def record_new_bases(items: list[EnrichedProduct], new_bases: dict[str, dict]):
    for item in items:
        if item.base.type != BaseMatchType.NEW:
            continue
        key = item.base.new_name_cs.strip().lower()
        entry = new_bases.setdefault(key, {"ref": f"N{len(new_bases) + 1:03d}", "name_cs": item.base.new_name_cs.strip(),
                                           "name_en": item.base.new_name_en.strip(), "products": 0})
        entry["products"] += 1


def to_record(item: EnrichedProduct, bases: dict[str, dict], provider: str, model: str,
              mismatch: str | None = None) -> dict:
    record = item.model_dump(mode="json")
    for flag in ("is_vegan", "is_vegetarian", "is_gluten_free", "is_lactose_free"):
        record[flag] = {"yes": True, "no": False}.get(record[flag])
    record["nutrition_mismatch"] = mismatch
    if item.base.type == BaseMatchType.EXISTING:
        record["base"]["id"] = bases[item.base.ref]["id"]
        record["base"]["name_cs"] = bases[item.base.ref]["name_cs"]
    record["model"] = f"{provider}/{model}"
    return record


def batches_by_category(products: list[dict], size: int) -> list[list[dict]]:
    ordered = sorted(products, key=lambda p: (p["off_category_tag"] or "~", next(iter(p["names"].values())).lower()))
    return [ordered[i:i + size] for i in range(0, len(ordered), size)]


REVIEW_QUEUE_FILE = DATA_DIR / "review_queue.json"
UNAVAILABLE_COOLDOWN_SECONDS = 600
MAX_PASSES = 4


QUOTA_USAGE_FILE = DATA_DIR / "quota_usage.json"
QUOTA_TIMEZONE = ZoneInfo("America/Los_Angeles")


class AllModelsExhausted(Exception):
    pass


class StopRequested(Exception):
    pass


class StopFlag:
    def __init__(self):
        self.requested = False

    def install(self):
        signal.signal(signal.SIGINT, self.handle)

    def handle(self, signum, frame):
        if self.requested:
            raise KeyboardInterrupt
        self.requested = True
        print("\nStopping after the current request and saving its result (Ctrl+C again to quit now) ...", flush=True)


def quota_day() -> str:
    return datetime.now(QUOTA_TIMEZONE).date().isoformat()


def load_quota_usage() -> Counter:
    if QUOTA_USAGE_FILE.exists():
        saved = json.loads(QUOTA_USAGE_FILE.read_text(encoding="utf-8"))
        if saved.get("day") == quota_day():
            return Counter(saved.get("requests", {}))
    return Counter()


def save_quota_usage(usage: Counter):
    QUOTA_USAGE_FILE.write_text(json.dumps({"day": quota_day(), "requests": dict(usage)}, indent=1), encoding="utf-8")


def is_unavailable_error(error: Exception) -> bool:
    text = str(error).lower()
    return any(word in text for word in ("503", "unavailable", "overloaded", "timeout", "timed out", "500", "502", "504"))


class ModelPool:
    def __init__(self, models: dict[str, tuple[str, str]], max_tokens: int, effort: str | None,
                 daily_limit: int, stop: StopFlag):
        self.models = models
        self.max_tokens = max_tokens
        self.effort = effort
        self.daily_limit = daily_limit
        self.stop = stop
        self.cooldown: dict[str, float] = {}
        self.usage = load_quota_usage()

    def used(self, label: str) -> int:
        return self.usage[label]

    def exhausted(self, label: str) -> bool:
        return self.usage[label] >= self.daily_limit

    def next_label(self) -> str:
        while True:
            if self.stop.requested:
                raise StopRequested()
            available = [l for l in self.models if not self.exhausted(l)]
            if not available:
                raise AllModelsExhausted()
            now = time.time()
            ready = [l for l in available if self.cooldown.get(l, 0) <= now]
            if ready:
                return ready[0]
            wait = min(self.cooldown[l] for l in available) - now
            print(f"  all models overloaded, waiting {wait / 60:.0f} min", flush=True)
            end = now + max(wait, 1)
            while time.time() < end and not self.stop.requested:
                time.sleep(min(5, max(end - time.time(), 0.1)))

    def call(self, batch, bases, new_bases, notes=None) -> tuple[list[EnrichedProduct], str]:
        label = self.next_label()
        provider, model = self.models[label]
        self.usage[label] += 1
        save_quota_usage(self.usage)
        limit = "" if self.daily_limit >= 10**9 else f"/{self.daily_limit}"
        print(f"  -> {label} request {self.used(label)}{limit}", flush=True)
        try:
            result = generate(build_prompt(batch, bases, new_bases, notes), EnrichedBatch, provider, model,
                              max_tokens=self.max_tokens, effort=self.effort)
        except Exception as error:
            if is_quota_error(error):
                print(f"  {label}: daily quota reached, switching model")
                self.usage[label] = max(self.usage[label], self.daily_limit)
                save_quota_usage(self.usage)
            else:
                print(f"  {label}: {str(error)[:120]} - paused for {UNAVAILABLE_COOLDOWN_SECONDS // 60} min, switching model")
                self.cooldown[label] = time.time() + UNAVAILABLE_COOLDOWN_SECONDS
            return [], label
        valid, errors = validate(result, batch, bases, new_bases)
        if errors:
            print(f"  {label}: {len(errors)} invalid items, e.g. {errors[0]}")
        return valid, label

    def process(self, batch, bases, new_bases, notes=None) -> dict[str, tuple[EnrichedProduct, str]]:
        done: dict[str, tuple[EnrichedProduct, str]] = {}
        remaining = list(batch)
        for _ in range(MAX_PASSES):
            items, label = self.call(remaining, bases, new_bases, notes)
            for item in items:
                done[item.barcode] = (item, label)
            remaining = [p for p in remaining if p["barcode"] not in done]
            if not remaining or self.stop.requested:
                break
        return done

    def summary(self) -> str:
        limit = "" if self.daily_limit >= 10**9 else f"/{self.daily_limit}"
        return ", ".join(f"{label} {self.used(label)}{limit}" for label in self.models)


def capitalize(text: str | None) -> str | None:
    return text[:1].upper() + text[1:] if text else text


def tidy(item: EnrichedProduct):
    item.name_cs = capitalize(item.name_cs)
    item.name_en = capitalize(item.name_en)
    item.product_type_cs = capitalize(item.product_type_cs)
    if item.base.type == BaseMatchType.NEW:
        item.base.new_name_cs = capitalize(item.base.new_name_cs)
        item.base.new_name_en = capitalize(item.base.new_name_en)


def load_review_queue() -> dict[str, str]:
    if REVIEW_QUEUE_FILE.exists():
        return json.loads(REVIEW_QUEUE_FILE.read_text(encoding="utf-8"))
    return {}


def save_review_queue(queue: dict[str, str]):
    REVIEW_QUEUE_FILE.write_text(json.dumps(queue, ensure_ascii=False, indent=1), encoding="utf-8")


def write_records(out, results, products, bases, pool, reviewed: bool):
    for barcode, (item, label) in results.items():
        tidy(item)
        use_existing_duplicate(item, bases)
        provider, model = pool.models[label]
        mismatch = check_nutrition([item], products, bases).get(barcode)
        record = to_record(item, bases, provider, model, mismatch)
        record["reviewed"] = reviewed
        out.write(json.dumps(record, ensure_ascii=False) + "\n")
    out.flush()


def flush_reviews(out, queue, products, bases, new_bases, pool, batch_size: int, force: bool) -> int:
    written = 0
    while queue and (force or len(queue) >= batch_size) and not pool.stop.requested:
        barcodes = list(queue)[:batch_size]
        notes = {b: queue[b] for b in barcodes}
        print(f"Review batch ({len(barcodes)} products) ...", flush=True)
        results = pool.process([products[b] for b in barcodes], bases, new_bases, notes)
        write_records(out, results, products, bases, pool, reviewed=True)
        record_new_bases([item for item, _ in results.values()], new_bases)
        for barcode in barcodes:
            if barcode in results:
                queue.pop(barcode, None)
        save_review_queue(queue)
        save_new_bases(new_bases)
        written += len(results)
        if len(results) < len(barcodes):
            break
    return written


def run(args):
    bases = load_bases()
    new_bases = load_new_bases()
    queue = load_review_queue()
    products = {p["barcode"]: p for p in load_off_products()}
    done = set()
    if RESULT_FILE.exists():
        with open(RESULT_FILE, encoding="utf-8") as f:
            done = {json.loads(line)["barcode"] for line in f}

    in_flight = in_flight_barcodes()
    todo = [p for p in products.values()
            if p["barcode"] not in done and p["barcode"] not in queue and p["barcode"] not in in_flight]
    if args.only_scanned:
        todo = sorted((p for p in todo if p["unique_scans"]), key=lambda p: -p["unique_scans"])
    if args.limit:
        todo = todo[:args.limit]
    stop = StopFlag()
    stop.install()
    daily_limit = 10**9 if args.tier == "paid" else args.daily_limit
    pool = ModelPool(parse_models(args.models), args.max_tokens, args.effort, daily_limit, stop)
    for entry in args.used:
        label, _, count = entry.partition("=")
        pool.usage[label] = max(pool.usage[label], int(count))
    save_quota_usage(pool.usage)
    batches = batches_by_category(todo, args.batch_size)
    target = len(done) + len(todo)
    print(f"{len(done)} done, {len(todo)} to do in {len(batches)} batches, {len(queue)} waiting for review, "
          f"{len(bases)} bases, {len(new_bases)} new bases, models: {', '.join(pool.models)}")

    finished = len(done)
    try:
        with open(RESULT_FILE, "a", encoding="utf-8") as out:
            for number, batch in enumerate(batches, start=1):
                if stop.requested:
                    break
                print(f"Batch {number}/{len(batches)} ({batch[0]['off_category_tag'] or 'no category'}) ...", flush=True)
                results = pool.process(batch, bases, new_bases)
                items = [item for item, _ in results.values()]
                notes = review_notes(items, products, bases)
                write_records(out, {b: r for b, r in results.items() if b not in notes}, products, bases, pool, reviewed=False)
                queue.update(notes)
                save_review_queue(queue)
                record_new_bases([item for b, (item, _) in results.items() if b not in notes], new_bases)
                save_new_bases(new_bases)
                finished += len(results) - len(notes)
                print(f"  {finished}/{target} done, {len(queue)} waiting for review | {pool.summary()}", flush=True)
                finished += flush_reviews(out, queue, products, bases, new_bases, pool, args.batch_size, force=False)
            if not stop.requested:
                finished += flush_reviews(out, queue, products, bases, new_bases, pool, args.batch_size, force=True)
    except AllModelsExhausted:
        print("All models reached their daily quota (resets at 9:00 Prague time). Run the same command then.")
    except StopRequested:
        pass
    if stop.requested:
        print("Stopped. Everything finished so far is saved, run the same command to continue.")
    print(f"Requests today: {pool.summary()}")
    print(ai_client.usage_summary())


def pilot_files(seed: int, tag: str = "") -> tuple[Path, Path]:
    suffix = f"_{tag}" if tag else ""
    if seed == 42:
        return PILOT_SAMPLE_FILE, DATA_DIR / f"pilot_compare{suffix}.csv"
    return DATA_DIR / f"pilot_sample_s{seed}.json", DATA_DIR / f"pilot_compare_s{seed}{suffix}.csv"


def data_summary(record: dict) -> str:
    flags = " ".join(f"{label}:{ {True: 'y', False: 'n', None: '?'}[record[key]] }"
                     for label, key in (("V", "is_vegan"), ("VG", "is_vegetarian"),
                                        ("GF", "is_gluten_free"), ("LF", "is_lactose_free")))
    allergens = ",".join(record["allergens"] or []) or "-"
    units = ",".join(f"{u['unit']} {u['grams']:g}" for u in record["units"]) or "-"
    return f"{flags} | {allergens} | {units}"


def pilot_sample(size: int, seed: int) -> list[dict]:
    sample_file, _ = pilot_files(seed)
    if sample_file.exists():
        barcodes = set(json.loads(sample_file.read_text()))
        return [p for p in load_off_products() if p["barcode"] in barcodes]

    used = set()
    for other in DATA_DIR.glob("pilot_sample*.json"):
        used |= set(json.loads(other.read_text()))
    by_category = defaultdict(list)
    for product in load_off_products():
        if product["barcode"] not in used:
            by_category[product["off_category_tag"] or "(none)"].append(product)
    rng = random.Random(seed)
    for products in by_category.values():
        rng.shuffle(products)
    categories = sorted(by_category, key=lambda c: -len(by_category[c]))
    sample = []
    while len(sample) < size:
        for category in categories:
            if by_category[category] and len(sample) < size:
                sample.append(by_category[category].pop())
    sample_file.write_text(json.dumps([p["barcode"] for p in sample]), encoding="utf-8")
    return sample


def base_label(record: dict) -> str:
    base = record["base"]
    if base["type"] == "existing":
        return base.get("name_cs") or base["ref"]
    if base["type"] == "new":
        return f"NEW: {base['new_name_cs']}"
    return "none"


def parse_models(entries: list[str]) -> dict[str, tuple[str, str]]:
    models = {}
    for entry in entries:
        label, _, spec = entry.partition("=")
        provider, _, model = spec.partition("/")
        if not label or provider not in ("gemini", "claude") or not model:
            raise SystemExit(f"Invalid --models entry '{entry}', expected label=provider/model")
        models[label] = (provider, model)
    return models


def pilot(args):
    bases = load_bases()
    sample = pilot_sample(args.sample, args.seed)
    _, compare_file = pilot_files(args.seed, args.tag)
    if compare_file.exists():
        with open(compare_file, encoding="utf-8") as f:
            if any(row["verdict"].strip() for row in csv.DictReader(f)):
                raise SystemExit(f"{compare_file} already has verdicts, use another --tag")

    models = parse_models(args.models)
    results = {}
    incomplete = []
    for label, (provider, model) in models.items():
        result_file = DATA_DIR / f"pilot_{label}_s{args.seed}.json"
        records = {}
        if result_file.exists() and label not in args.rerun:
            records = json.loads(result_file.read_text(encoding="utf-8"))
        todo = [p for p in sample if p["barcode"] not in records]
        if not todo:
            print(f"{label}: using complete results from {result_file} (--rerun {label} to run again)")
            results[label] = records
            continue
        if records:
            print(f"{label}: {len(records)} products saved, {len(todo)} left")

        new_bases: dict[str, dict] = {}
        for record in records.values():
            if record["base"]["type"] == "new":
                key = record["base"]["new_name_cs"].strip().lower()
                new_bases.setdefault(key, {"ref": f"N{len(new_bases) + 1:03d}", "name_cs": record["base"]["new_name_cs"],
                                           "name_en": record["base"]["new_name_en"], "products": 0})
        started = time.time()
        for number, batch in enumerate(batches_by_category(todo, args.batch_size), start=1):
            print(f"{label} batch {number} ({len(batch)} products, {provider}/{model}) ...", flush=True)
            try:
                items, mismatches = enrich_batch(batch, bases, new_bases, provider, model, args.max_tokens, args.effort)
            except QuotaExceeded:
                print(f"{label}: daily quota reached, the rest runs next time with the same command")
                break
            record_new_bases(items, new_bases)
            records.update({i.barcode: to_record(i, bases, provider, model, mismatches.get(i.barcode)) for i in items})
            result_file.write_text(json.dumps(records, ensure_ascii=False, indent=1), encoding="utf-8")
        print(f"{label}: {len(records)}/{len(sample)} products, {(time.time() - started) / 60:.0f} min")
        results[label] = records
        if len(records) < len(sample):
            incomplete.append(label)

    compare_rows, detail_rows, agree = [], [], 0
    for product in sample:
        records = {label: results[label].get(product["barcode"]) for label in models}
        labels = {label: base_label(r) if r else "(missing)" for label, r in records.items()}
        same = len({l.lower() for l in labels.values()}) == 1
        agree += same
        info = {"barcode": product["barcode"], "name": next(iter(product["names"].values())),
                "brand": product["brand"] or ""}
        compare_rows.append({"verdict": "", "agree": "y" if same else "n", **info,
                             **{f"{label}_base": labels[label] for label in models}})
        detail = dict(info)
        for label, record in records.items():
            detail[f"{label}_type"] = record["product_type_cs"] if record else ""
            detail[f"{label}_kind"] = record["kind"] if record else ""
            detail[f"{label}_confidence"] = record["base"]["confidence"] if record else ""
            detail[f"{label}_mismatch"] = (record["nutrition_mismatch"] or "") if record else ""
            detail[f"{label}_data"] = data_summary(record) if record and "units" in record else ""
        detail_rows.append(detail)

    order = {r["barcode"]: i for i, r in enumerate(sorted(compare_rows, key=lambda r: (r["agree"], r["name"].lower())))}
    compare_rows.sort(key=lambda r: order[r["barcode"]])
    detail_rows.sort(key=lambda r: order[r["barcode"]])
    details_file = compare_file.with_name(compare_file.name.replace("pilot_compare", "pilot_details"))
    for path, rows in ((compare_file, compare_rows), (details_file, detail_rows)):
        with open(path, "w", encoding="utf-8", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=list(rows[0].keys()))
            writer.writeheader()
            writer.writerows(rows)
    print(f"All models agree on {agree}/{len(sample)} -> {compare_file} (details: {details_file.name})")
    if incomplete:
        print(f"Not complete yet: {', '.join(incomplete)} - run the same command again to finish them")
    print(ai_client.usage_summary())


def pilot_score(args):
    _, compare_file = pilot_files(args.seed, args.tag)
    with open(compare_file, encoding="utf-8") as f:
        rows = list(csv.DictReader(f))
    labels = [c.removesuffix("_base") for c in rows[0] if c.endswith("_base")]
    score = Counter()
    reviewed = 0
    for row in rows:
        tokens = {t for t in re.split(r"[,\s]+", row["verdict"].strip().lower()) if t}
        if not tokens and row["agree"] == "y":
            tokens = {"="}
        if not tokens:
            continue
        reviewed += 1
        for label in labels:
            if "=" in tokens or label.lower() in tokens:
                score[label] += 1
    for label in labels:
        print(f"{label}: {score[label]}/{reviewed} correct ({score[label] / reviewed:.0%})")


MANUAL_DIR = DATA_DIR / "manual"


def chat_instructions(batch_size: int) -> str:
    text = PROMPT
    text = text.replace("BASE INGREDIENTS (ref|czech name|kcal per 100 g):\n{bases}",
                        "BASE INGREDIENTS: the project file bases.txt (ref|czech name|kcal per 100 g).")
    text = text.replace("NEW BASES PROPOSED IN EARLIER BATCHES (ref|czech name):\n{new_bases}",
                        "NEW BASES: reuse the exact name of a new base you already proposed in this chat when it fits.")
    text = text.replace('10. A product with "review_note" was checked by code: follow the note.\n', "")
    text = text.replace("PRODUCTS:\n{products}\n", "")
    text = text.replace('   - type "new" with a ref from NEW BASES if one of them is the same food.\n',
                        '   - type "new" with the same new_name_cs if you already proposed that base in this chat.\n')
    schema = json.dumps(EnrichedProduct.model_json_schema(), ensure_ascii=False, separators=(",", ":"))
    example = {
        "barcode": "8594001234567", "name_cs": "Polotučné mléko", "name_en": "Semi-skimmed milk",
        "kind": "cooking_ingredient", "product_type_cs": "Polotučné mléko",
        "base": {"type": "existing", "ref": "B123", "new_name_cs": None, "new_name_en": None, "confidence": "high"},
        "shopping_category": "DAIRY", "default_unit": "ml", "density_g_per_ml": 1.03,
        "units": [{"unit": "cup", "grams": 250}], "allergens": ["milk"],
        "is_vegan": "no", "is_vegetarian": "yes", "is_gluten_free": "yes", "is_lactose_free": "no",
    }
    return f"""{text}
INPUT
The user attaches a file with up to {batch_size} products, one JSON object per line.

OUTPUT
- Process every product in the file, none may be skipped.
- One JSON object per product, one object per line (JSONL), in the same order as the input.
- Create the result as a downloadable file named results_<name of the attached file>.
  If you cannot create files, put the whole JSONL into one code block and nothing else.
- Every object must match this JSON schema:
{schema}
- Example line:
{json.dumps(example, ensure_ascii=False)}
"""


def export_chunks(args):
    if args.seed is not None:
        products = pilot_sample(args.sample, args.seed)
        name = f"pilot_s{args.seed}"
    else:
        products = load_off_products()
        if args.only_scanned:
            products = sorted((p for p in products if p["unique_scans"]), key=lambda p: -p["unique_scans"])
        name = "scanned" if args.only_scanned else "all"
    out = MANUAL_DIR / name
    out.mkdir(parents=True, exist_ok=True)

    bases = load_bases()
    (out / "bases.txt").write_text("\n".join(f"{ref}|{row['name_cs']}|{to_float(row.get('calories')) or 0:g}"
                                             for ref, row in bases.items()) + "\n", encoding="utf-8")
    (out / "instructions.md").write_text(chat_instructions(args.size), encoding="utf-8")
    batches = batches_by_category(products, args.size)
    for number, batch in enumerate(batches, start=1):
        with open(out / f"chunk_{number:03d}.jsonl", "w", encoding="utf-8") as f:
            for product in batch:
                f.write(json.dumps(product_input(product), ensure_ascii=False) + "\n")
    (out / "results").mkdir(exist_ok=True)
    print(f"{len(products)} products in {len(batches)} chunks -> {out}")


def read_manual_results(folder: Path) -> list[dict]:
    rows = []
    for path in sorted(folder.glob("*")):
        if path.is_dir():
            continue
        for line in path.read_text(encoding="utf-8").splitlines():
            line = line.strip()
            if line.startswith("{"):
                try:
                    rows.append(json.loads(line))
                except json.JSONDecodeError:
                    print(f"  {path.name}: invalid JSON line skipped")
    return rows


def import_manual(args):
    folder = MANUAL_DIR / args.name / "results"
    bases = load_bases()
    products = {p["barcode"]: p for p in load_off_products()}
    new_bases: dict[str, dict] = {}
    records, problems = {}, Counter()

    for raw in read_manual_results(folder):
        try:
            item = EnrichedProduct.model_validate(raw)
        except Exception:
            problems["does not match the schema"] += 1
            continue
        if item.barcode not in products:
            problems["unknown barcode"] += 1
            continue
        valid, errors = validate(EnrichedBatch(items=[item]), [products[item.barcode]], bases, new_bases)
        if not valid:
            problems[errors[0].split(": ", 1)[1]] += 1
            continue
        item = valid[0]
        use_existing_duplicate(item, bases)
        mismatch = check_nutrition([item], products, bases).get(item.barcode)
        note = review_notes([item], products, bases).get(item.barcode)
        record = to_record(item, bases, "claude", args.model, mismatch)
        record["review_note"] = note
        records[item.barcode] = record
        record_new_bases([item], new_bases)

    print(f"{len(records)} products imported from {folder}")
    for problem, count in problems.most_common():
        print(f"  skipped {count}: {problem}")
    print(f"  {sum(1 for r in records.values() if r['review_note'])} products have a review note")

    if args.seed is not None:
        target = DATA_DIR / f"pilot_{args.label}_s{args.seed}.json"
        target.write_text(json.dumps(records, ensure_ascii=False, indent=1), encoding="utf-8")
        missing = [p["barcode"] for p in pilot_sample(100, args.seed) if p["barcode"] not in records]
        print(f"-> {target}" + (f", missing {len(missing)} of the sample" if missing else ""))
    else:
        done = set()
        if RESULT_FILE.exists():
            done = {json.loads(line)["barcode"] for line in RESULT_FILE.read_text(encoding="utf-8").splitlines()}
        with open(RESULT_FILE, "a", encoding="utf-8") as out:
            for barcode, record in records.items():
                if barcode not in done:
                    out.write(json.dumps(record, ensure_ascii=False) + "\n")
        print(f"-> appended to {RESULT_FILE}")


def pilot_check(args):
    _, compare_file = pilot_files(args.seed, args.tag)
    aliases = dict(a.split("=", 1) for a in args.aliases)
    candidate = json.loads((DATA_DIR / f"pilot_{args.label}_s{args.seed}.json").read_text(encoding="utf-8"))
    candidate = {k.lstrip("0"): v for k, v in candidate.items()}
    with open(compare_file, encoding="utf-8") as f:
        rows = list(csv.DictReader(f))

    matched, review = 0, []
    for row in rows:
        record = candidate.get(row["barcode"].lstrip("0"))
        tokens = {t for t in re.split(r"[,\s]+", row["verdict"].strip().lower()) if t}
        labels = [c.removesuffix("_base") for c in row if c.endswith("_base")]
        if "=" in tokens:
            accepted_labels = labels
        else:
            accepted_labels = [aliases.get(t, t) for t in tokens if aliases.get(t, t) in labels]
        accepted = sorted({row[f"{l}_base"] for l in accepted_labels if row[f"{l}_base"] != "(missing)"})
        answer = base_label(record) if record else "(missing)"
        if answer.lower() in {a.lower() for a in accepted}:
            matched += 1
            continue
        review.append({"verdict": "", "barcode": row["barcode"], "name": row["name"], "brand": row["brand"],
                       f"{args.label}_base": answer, "accepted_bases": " | ".join(accepted) or "(none were right)",
                       f"{args.label}_type": record["product_type_cs"] if record else "",
                       f"{args.label}_data": data_summary(record) if record else "",
                       "review_note": (record or {}).get("review_note") or ""})

    out = DATA_DIR / f"pilot_check_{args.label}_s{args.seed}.csv"
    if review:
        with open(out, "w", encoding="utf-8", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=list(review[0].keys()))
            writer.writeheader()
            writer.writerows(review)
    print(f"{args.label}: {matched}/{len(rows)} match an answer you accepted, {len(review)} to review -> {out}")
    print('Fill verdict with y (right) or n (wrong), then: pilot-check ... --score')


def pilot_check_score(args):
    out = DATA_DIR / f"pilot_check_{args.label}_s{args.seed}.csv"
    _, compare_file = pilot_files(args.seed, args.tag)
    with open(compare_file, encoding="utf-8") as f:
        total = sum(1 for _ in csv.DictReader(f))
    with open(out, encoding="utf-8") as f:
        review = list(csv.DictReader(f))
    right = sum(1 for r in review if r["verdict"].strip().lower() in ("y", "yes", "a", "ano"))
    print(f"{args.label}: {total - len(review) + right}/{total} correct")


BATCH_JOBS_FILE = DATA_DIR / "batch_jobs.json"
TOKENS_PER_PRODUCT = {"low": (470, 260), "medium": (480, 780), "high": (620, 1030)}
FINISHED_STATES = {"JOB_STATE_SUCCEEDED", "JOB_STATE_PARTIALLY_SUCCEEDED", "JOB_STATE_FAILED",
                   "JOB_STATE_CANCELLED", "JOB_STATE_EXPIRED"}


def load_batch_jobs() -> list[dict]:
    if BATCH_JOBS_FILE.exists():
        return json.loads(BATCH_JOBS_FILE.read_text(encoding="utf-8"))
    return []


def save_batch_jobs(jobs: list[dict]):
    BATCH_JOBS_FILE.write_text(json.dumps(jobs, ensure_ascii=False, indent=1), encoding="utf-8")


def in_flight_barcodes() -> set[str]:
    return {b for job in load_batch_jobs() if not job.get("collected")
            for request in job["requests"] for b in request["barcodes"]}


def done_barcodes() -> set[str]:
    if not RESULT_FILE.exists():
        return set()
    with open(RESULT_FILE, encoding="utf-8") as f:
        return {json.loads(line)["barcode"] for line in f}


def batch_submit(args):
    bases = load_bases()
    new_bases = load_new_bases()
    queue = load_review_queue()
    products = {p["barcode"]: p for p in load_off_products()}
    busy = done_barcodes() | in_flight_barcodes()

    if args.reviews:
        barcodes = [b for b in queue if b not in in_flight_barcodes()]
        groups = [barcodes[i:i + args.batch_size] for i in range(0, len(barcodes), args.batch_size)]
        batches = [[products[b] for b in group] for group in groups]
    else:
        todo = [p for p in products.values() if p["barcode"] not in busy and p["barcode"] not in queue]
        if args.only_scanned:
            todo = sorted((p for p in todo if p["unique_scans"]), key=lambda p: -p["unique_scans"])
        if args.budget:
            per_product = ai_client.estimated_cost(args.model, *TOKENS_PER_PRODUCT[args.effort], batch=True)
            todo = todo[:int(args.budget / per_product)]
        if args.limit:
            todo = todo[:args.limit]
        batches = batches_by_category(todo, args.batch_size)

    count = sum(len(b) for b in batches)
    estimate = ai_client.estimated_cost(args.model, *(t * count for t in TOKENS_PER_PRODUCT[args.effort]), batch=True)
    print(f"{'Review' if args.reviews else 'Main'} batch job: {count} products in {len(batches)} requests, "
          f"model {args.model}, effort {args.effort}, estimated cost ~${estimate:.2f} (batch price)")
    if not batches or args.dry_run:
        return

    requests, prompts = [], []
    for batch in batches:
        notes = {p["barcode"]: queue[p["barcode"]] for p in batch} if args.reviews else None
        prompts.append(build_prompt(batch, bases, new_bases, notes))
        requests.append({"barcodes": [p["barcode"] for p in batch], "notes": notes})
    name = ai_client.submit_gemini_batch(args.model, prompts, EnrichedBatch, args.max_tokens, args.effort,
                                         f"pinula-{'review' if args.reviews else 'main'}-{int(time.time())}")
    jobs = load_batch_jobs()
    jobs.append({"name": name, "model": args.model, "kind": "review" if args.reviews else "main",
                 "created": datetime.now().isoformat(timespec="seconds"), "requests": requests, "collected": False})
    save_batch_jobs(jobs)
    print(f"Submitted {name}. Check with: python off_enrich.py batch-status")


def batch_status(args):
    jobs = [j for j in load_batch_jobs() if args.all or not j.get("collected")]
    if not jobs:
        print("No batch jobs waiting to be collected.")
    for job in jobs:
        if job.get("collected"):
            print(f"{job['name']}  {job['kind']}  collected  {job.get('summary', '')}")
            continue
        remote = ai_client.get_gemini_batch(job["name"])
        stats = remote.completion_stats
        stats_text = f"  {stats}" if stats else ""
        products = sum(len(r["barcodes"]) for r in job["requests"])
        print(f"{job['name']}  {job['kind']}  {products} products  {remote.state.name}  created {job['created']}{stats_text}")


def batch_collect(args):
    bases = load_bases()
    new_bases = load_new_bases()
    queue = load_review_queue()
    products = {p["barcode"]: p for p in load_off_products()}
    jobs = load_batch_jobs()
    pool = ModelPool({}, 0, None, 0, StopFlag())

    with open(RESULT_FILE, "a", encoding="utf-8") as out:
        for job in jobs:
            if job.get("collected"):
                continue
            remote = ai_client.get_gemini_batch(job["name"])
            state = remote.state.name
            if state not in FINISHED_STATES:
                print(f"{job['name']}: {state}, not finished yet")
                continue

            label = job["model"]
            pool.models = {label: ("gemini", job["model"])}
            responses = (remote.dest.inlined_responses or []) if remote.dest else []
            by_index = {}
            for position, response in enumerate(responses):
                index = int((response.metadata or {}).get("index", position))
                by_index[index] = response

            written, queued, failed, tokens_in, tokens_out = 0, 0, 0, 0, 0
            for index, request in enumerate(job["requests"]):
                batch = [products[b] for b in request["barcodes"]]
                response = by_index.get(index)
                valid = []
                if response is not None and response.response is not None:
                    meta = response.response.usage_metadata
                    if meta:
                        tokens_in += meta.prompt_token_count or 0
                        tokens_out += ai_client.output_tokens(meta)
                    try:
                        result = EnrichedBatch.model_validate_json(response.response.text)
                        valid, _ = validate(result, batch, bases, new_bases)
                    except Exception as error:
                        print(f"  request {index}: unreadable response ({str(error)[:80]})")
                elif response is not None and response.error:
                    print(f"  request {index}: {response.error}")

                results = {item.barcode: (item, label) for item in valid}
                if job["kind"] == "review":
                    write_records(out, results, products, bases, pool, reviewed=True)
                    for barcode in results:
                        queue.pop(barcode, None)
                    record_new_bases(valid, new_bases)
                    written += len(results)
                else:
                    notes = review_notes(valid, products, bases)
                    write_records(out, {b: r for b, r in results.items() if b not in notes}, products, bases,
                                  pool, reviewed=False)
                    queue.update(notes)
                    record_new_bases([i for i in valid if i.barcode not in notes], new_bases)
                    written += len(results) - len(notes)
                    queued += len(notes)
                failed += len(batch) - len(valid)

            cost = ai_client.estimated_cost(job["model"], tokens_in, tokens_out, batch=True) or 0
            job["collected"] = True
            job["summary"] = (f"{written} written, {queued} queued for review, {failed} failed, "
                              f"{tokens_in} in / {tokens_out} out tokens, ~${cost:.2f}")
            print(f"{job['name']} ({state}): {job['summary']}")
            save_review_queue(queue)
            save_new_bases(new_bases)
            save_batch_jobs(jobs)
    if queue:
        print(f"{len(queue)} products wait for review: python off_enrich.py batch-submit --reviews")
    print("Failed products are not marked as done, the next batch-submit or run picks them up again.")


def main():
    parser = argparse.ArgumentParser(description="Map OFF products to base ingredients with AI")
    sub = parser.add_subparsers(dest="command", required=True)

    def common(p):
        p.add_argument("--batch-size", type=int, default=50)
        p.add_argument("--max-tokens", type=int, default=64000)
        p.add_argument("--effort", choices=["low", "medium", "high"], default="low",
                       help="How much the model thinks (Claude effort, Gemini thinking level; ignored for lite models)")

    p = sub.add_parser("pilot", help="Run the same sample through several models and compare")
    p.add_argument("--models", nargs="+", default=["gemini=gemini/gemini-3.5-flash-lite", "claude=claude/claude-haiku-5-5"],
                   help="label=provider/model, e.g. haiku-v3=claude/claude-haiku-5-5")
    p.add_argument("--rerun", nargs="*", default=[], help="Labels to run again even if their results are complete")
    p.add_argument("--sample", type=int, default=200)
    p.add_argument("--seed", type=int, default=42, help="Another seed draws a new sample without earlier products")
    p.add_argument("--tag", default="", help="Suffix of the compare file, e.g. v4")
    common(p)
    p.set_defaults(func=pilot)

    s = sub.add_parser("pilot-score", help="Count correct answers from the verdict column")
    s.add_argument("--seed", type=int, default=42)
    s.add_argument("--tag", default="")
    s.set_defaults(func=pilot_score)

    r = sub.add_parser("run", help="Enrich all products (resumable, switches models on quota or overload)")
    r.add_argument("--models", nargs="+", required=True,
                   help="label=provider/model in order of preference, e.g. gemini38=gemini/gemini-3.8-flash")
    r.add_argument("--limit", type=int)
    r.add_argument("--tier", choices=["free", "paid"], default="free",
                   help="paid: no daily request limit, the summary shows the estimated cost")
    r.add_argument("--daily-limit", type=int, default=20, help="Free requests per model per day")
    r.add_argument("--used", nargs="*", default=[],
                   help="Requests already used today elsewhere, e.g. gemini38=12 (see AI Studio usage)")
    r.add_argument("--only-scanned", action="store_true", help="Only products scanned by OFF users, most scanned first")
    common(r)
    r.set_defaults(func=run)

    b = sub.add_parser("batch-submit", help="Send products as a Gemini Batch API job (paid tier, 50 % cheaper)")
    b.add_argument("--model", default="gemini-3.8-flash")
    b.add_argument("--only-scanned", action="store_true")
    b.add_argument("--limit", type=int)
    b.add_argument("--budget", type=float, help="Limit the number of products to roughly this many USD")
    b.add_argument("--reviews", action="store_true", help="Send the review queue instead of new products")
    b.add_argument("--dry-run", action="store_true", help="Only print what would be sent and the estimate")
    common(b)
    b.set_defaults(func=batch_submit)

    bs = sub.add_parser("batch-status", help="Show batch jobs")
    bs.add_argument("--all", action="store_true", help="Also show collected jobs")
    bs.set_defaults(func=batch_status)

    bc = sub.add_parser("batch-collect", help="Download and save results of finished batch jobs")
    bc.set_defaults(func=batch_collect)

    e = sub.add_parser("export-chunks", help="Prepare files for processing in a Claude chat")
    e.add_argument("--seed", type=int, help="Export this pilot sample instead of the catalogue")
    e.add_argument("--sample", type=int, default=100)
    e.add_argument("--only-scanned", action="store_true")
    e.add_argument("--size", type=int, default=50)
    e.set_defaults(func=export_chunks)

    m = sub.add_parser("import-manual", help="Validate and import results downloaded from a Claude chat")
    m.add_argument("name", help="Folder name under data/enrich/manual, e.g. pilot_s44")
    m.add_argument("--seed", type=int, help="Save as pilot results for this seed")
    m.add_argument("--label", default="sonnet-chat")
    m.add_argument("--model", default="claude-sonnet-5-5-chat")
    m.set_defaults(func=import_manual)

    c = sub.add_parser("pilot-check", help="Compare one model with your verdicts in an existing compare file")
    c.add_argument("--seed", type=int, required=True)
    c.add_argument("--tag", default="")
    c.add_argument("--label", required=True)
    c.add_argument("--aliases", nargs="*", default=[], help="Verdict abbreviations, e.g. g38=gemini38-v4")
    c.add_argument("--score", action="store_true", help="Count the result after filling the verdict column")
    c.set_defaults(func=lambda a: pilot_check_score(a) if a.score else pilot_check(a))

    args = parser.parse_args()
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    args.func(args)


if __name__ == "__main__":
    main()

# This script builds up a json data file for each item.

import json
from pathlib import Path
from typing import Any, Dict, List


from palworld_data_load import (
    UnrealObject,
    get_blueprint,
    l10n_localization_importer,
    load_datatable_json_tree,
)
from palworld_text_util import TextTable
# Not dealing with configs and path inheritance
# from config.name_map import RARITY_NAME_MAP

# Define root input dir
root_input_dir = r"_input/v1.1.0"
blueprint_dir = root_input_dir + r"/Blueprint"
mega_dict = load_datatable_json_tree(root_input_dir + r"/DataTable", AsUEObj=True)

# Import localization
lionlocal = l10n_localization_importer(root_input_dir + r"/L10N")

# build alltext table.
alltext = TextTable(lionlocal["en"])

RARITY_NAME_MAP = {
    0: "Common",
    1: "Uncommon",
    2: "Rare",
    3: "Epic",
    4: "Legendary",
    "RARITY_COMMON": "Common",
    "RARITY_UNCOMMON": "Uncommon",
    "RARITY_RARE": "Rare",
    "RARITY_EPIC": "Epic",
    "RARITY_LEGENDARY": "Legendary",
}


def _resolve_passive_skill_list(alltext, row: UnrealObject) -> str:
    ids = [
        row.PassiveSkillName,
        row.PassiveSkillName2,
        row.PassiveSkillName3,
        row.PassiveSkillName4,
    ]

    names = []
    for pid in ids:
        if not pid or pid.lower() == "none":
            continue
        names.append(alltext.get_string("PASSIVE", pid))

    return names


def assign_valid(
    inputdict: UnrealObject, outputdict: Dict[str, Any], sourcename: str, newname: str
):
    """Add the field if it isn't nullable."""
    if sourcename in inputdict:
        if inputdict.get(sourcename):
            outputdict[newname] = inputdict.get(sourcename)


def _weapon_subtype(type_b_leaf: str) -> str:
    ranged = {
        "WeaponBow",
        "WeaponAssaultRifle",
        "WeaponShotgun",
        "WeaponCrossbow",
        "WeaponFlameThrower",
        "WeaponRocketLauncher",
        "WeaponHandgun",
        "WeaponGatlingGun",
    }

    if type_b_leaf in ranged:
        return "Ranged"

    if type_b_leaf == "WeaponThrowObject":
        return "Grenade"

    if type_b_leaf in {"WeaponFishingRod", "WeaponGrapplingGun", "WeaponMetalDetector"}:
        return "Tool"

    if type_b_leaf == "WeaponMelee":
        # Tool override by production name (case sensitive as requested)
        # if (
        #     (" Pickaxe" in display_name)
        #     or (" Axe" in display_name)
        #     or ("Sphere Launcher" in display_name)
        # ):
        #     return "Tool"
        return "Melee"

    return ""


def _armor_subtype(type_b_leaf: str) -> str:
    if type_b_leaf == "ArmorBody":
        return "Body Armor"
    if type_b_leaf == "ArmorHead":
        return "Head Armor"
    if type_b_leaf == "Shield":
        return "Shield"
    return ""


def _build_consume_effect(
    key: str,
    value_object: UnrealObject,
    food_effects: Dict[str, UnrealObject],
    talent_up_items: Dict[str, UnrealObject],
    gain_status_points: Dict[str, UnrealObject],
    fishing_bait: Dict[str, UnrealObject],
) -> str:
    """Attempt to build the consume effect"""
    parts: List[str] = []

    for idx in (1, 2, 3):
        effect_id = value_object.get(f"GrantEffect{idx}Id")
        effect_time = value_object.get(f"GrantEffect{idx}Time")

        if effect_id and effect_id != "0":
            if effect_time and effect_time != "0":
                parts.append(f"{effect_id} ({effect_time}s)")
            else:
                parts.append(effect_id)
    skillname = value_object.WazaID.split("::")[-1]
    if skillname != "None":
        # Add a new skill?
        # TODO: Add if needed
        pass
        # parts.append(f"{effecttype} {'+'+ str(effectvalue) if effectvalue else ""} ({effect_time}s)")
    if key in food_effects:
        food_effect = food_effects[key]
        effect_time = food_effect["EffectTime"]
        for idx in (1, 2):
            effecttype = food_effect.get(f"EffectType{idx}").split("::")[-1]
            effectvalue = food_effect.get(f"EffectValue{idx}")
            if effecttype != "None":
                parts.append(
                    f"{effecttype} {'+' + str(effectvalue) if effectvalue else ''} ({effect_time}s)"
                )
    if key in talent_up_items:
        food_effect = talent_up_items[key]
        effecttype = food_effect.get("TalentType").split("::")[-1]
        effectvalue = food_effect.get("addValue")
        if effecttype != "None":
            parts.append(
                f"{effecttype} {'+' + str(effectvalue) if effectvalue else ''}"
            )
    if key in gain_status_points:
        status_point_change = gain_status_points[key]
        mapping = {
            "MaxHP": "Health",
            "MaxSP": "Stamina",
            "Power": "Attack",
            "WorkSpeed": "Work Speed",
            "MaxInventoryWeight": "Weight",
        }
        for k, name in mapping.items():
            if status_point_change[k]:
                parts.append(f"{name} {'+' + str(status_point_change[k])}")
    if key in fishing_bait:
        pass

    return ", ".join(parts)


def create_recipe(key: str, value: UnrealObject, recipes: Dict[str, UnrealObject]):
    newrecipe = {}
    if key in recipes:
        print("has recipie", key)

        recipe = recipes[key]
        work_amount = recipe.WorkAmount
        required_blueprint = recipe.UnlockItemID
        prod_count = recipe.Product_Count

        materials = []
        for i in (1, 2, 3, 4, 5):
            matid = recipe[f"Material{i}_Id"]
            matcount = recipe[f"Material{i}_Count"]
            print(matid)
            if matid != "None" and matcount > 0:
                name = alltext.get_string("ITEM_NAME", matid)
                if name and name != "en Text":
                    materials.append(f"{name}*{matcount}")
                else:
                    print(f"{matid}, {name}")
                    input("Invalid Item detected!")

        craft_exp = recipe.CraftExpRate

        newrecipe = {
            "materials": materials,
            "work_amount": work_amount,
            "production_count": prod_count,
            "craft_exp_rate": craft_exp,
        }
        if required_blueprint != "None":
            newrecipe["required_schematic"] = alltext.get_string(
                "ITEM_NAME", required_blueprint
            )

    return newrecipe


def build_full_base_event_data_json():
    base_camp_san_events = mega_dict["BaseCamp"]["DT_BaseCampWorkerEventDataTable"][0]

    complete_item_json = {}
    for key, value in base_camp_san_events.items():
        value_object = value
        print(key, value)
        bp = get_blueprint(f"BP_PalBaseCampWorkerEvent_{key}", blueprint_dir)
        print(len(bp))
        continue

    # Export to _output
    export_dir = Path("./_output")
    export_dir.mkdir(exist_ok=True)

    with open(export_dir / "base_event_data.json", "w", encoding="utf-8") as f:
        json.dump(complete_item_json, f, indent=4, ensure_ascii=False)


if __name__ == "__main__":
    build_full_base_event_data_json()

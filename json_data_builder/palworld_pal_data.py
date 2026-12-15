# This script builds up a json data file for each item.

import json
from pathlib import Path
from typing import Any, Dict, List


from palworld_data_load import (
    UnrealObject,
    l10n_localization_importer,
    load_datatable_json_tree,
)
from palworld_text_util import TextTable
# Not dealing with configs and path inheritance
# from config.name_map import RARITY_NAME_MAP

# Define root input dir
root_input_dir = r"_input/v1.0.1"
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


def build_full_pal_data_json():
    pals = mega_dict["Character"]["DT_PalMonsterParameter"][0]
    iconsout = mega_dict["Character"]["DT_PalCharacterIconDataTable"][0]
    passivesout = mega_dict["PassiveSkill"]["DT_PartnerSkillParameter"][0]
    ico = {}
    passives = {}
    for i, v in iconsout.items():
        ico[i.lower()] = v
    for i, v in passivesout.items():
        passives[i.lower()] = v

    complete_item_json = {}
    for key, value in pals.items():
        value_object = value
        if "BOSS_" in key:
            continue
        if "GYM_" in key:
            continue
        if "RAID_" in key:
            continue
        if "SUMMON_" in key:
            continue
        if "PREDATOR_" in key:
            continue
        if "_Oilrig" in key:
            continue
        # Name and description
        name = alltext.get_string("PAL_NAME", key)
        if value_object.OverrideNameTextID != "None":
            name = alltext.get_string("", value_object.OverrideNameTextID)
        if not name:
            continue
        if name in ["en_text", "Dragostrophe", "None"]:
            continue
        item_output_dict = {"name": name, "key": key}

        if key.lower() in ico:
            # print(ico[key.lower()])
            item_output_dict["icon"] = ico[key.lower()]["Icon"]["AssetPathName"].split(
                "."
            )[-1]
            # input()
        else:
            print("NO", key, "in icons has name", name)
            continue

        if key.lower() in passives:
            # print(ico[key.lower()])
            item_output_dict["passive"] = passives[key.lower()].model_dump()
            # input()
        else:
            print("NO", key, "in passives has name", name)
            continue
        if name is not None and name != "en Text":
            if name not in complete_item_json:
                complete_item_json[name] = item_output_dict

    # Export to _output
    export_dir = Path("./_output")
    export_dir.mkdir(exist_ok=True)

    with open(export_dir / "pal_data.json", "w", encoding="utf-8") as f:
        json.dump(complete_item_json, f, indent=4, ensure_ascii=False)


if __name__ == "__main__":
    build_full_pal_data_json()

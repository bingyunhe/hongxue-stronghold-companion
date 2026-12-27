"""Build local skill descriptions and compact RGB icon references for the custom roster."""
import argparse
import base64
import json
from pathlib import Path

from PIL import Image
from build_operator_profiles import skill_of
import upstream


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tables", nargs="?", type=Path)
    parser.add_argument("--gamedata", type=Path)
    parser.add_argument("icons", type=Path)
    parser.add_argument("--data", type=Path, default=Path(__file__).resolve().parent)
    parser.add_argument("--operator", help="Regenerate only this operator, preserving the other skill entries")
    args = parser.parse_args()
    if bool(args.tables) == bool(args.gamedata):
        parser.error("请指定 --gamedata 或本地表目录")
    tables = upstream.excel(args.gamedata or args.tables)

    def read(name):
        return json.loads((tables / (name + ".json")).read_text(encoding="utf-8-sig"))
    catalogue = json.loads((args.data / "custom_operators.json").read_text(encoding="utf-8"))
    season_id, version_id = catalogue["season"].split("/")
    season = read("activity_table")["activity"]["AUTOCHESS"][season_id][version_id]
    chess = season["charChessDataDict"]
    levels = {(chess[key]["status"]["skillLevel"], chess[chess[key]["upgradeChessId"]]["status"]["skillLevel"])
              for key in season["diyChessDict"]}
    normal, elite = levels.pop()
    if levels:
        raise ValueError("Custom slots use different skill levels")
    chars, skills = read("character_table"), read("skill_table")
    output = args.data / "custom_skills.json"
    operators = catalogue["operators"]
    result = {}
    if args.operator is not None:
        operators = [op for op in operators if op["name"] == args.operator]
        if not operators:
            parser.error(f"Unknown custom operator: {args.operator}")
        result = json.loads(output.read_text(encoding="utf-8"))
    for op in operators:
        char = chars[op["sourceCharId"]]
        options = []
        for index, entry in enumerate(char["skills"]):
            sid = entry["skillId"]
            icon = skills[sid]["iconId"] or sid
            filename = f"skill_icon_{icon}.png" if args.gamedata else f"{icon}.png"
            with Image.open(args.icons / filename) as image:
                rgba = image.convert("RGBA")
                canvas = Image.new("RGB", rgba.size)
                canvas.paste(rgba, mask=rgba.getchannel("A"))
                signature = canvas.resize((12, 12), Image.Resampling.BOX).tobytes()
            options.append({"id": sid, "normal": skill_of(char, index, normal, skills),
                            "elite": skill_of(char, index, elite, skills),
                            "signature": base64.b64encode(signature).decode()})
        result[op["name"]] = options
    output.write_text(json.dumps(dict(sorted(result.items())), ensure_ascii=False, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()

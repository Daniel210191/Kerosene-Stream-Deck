"""Convert the trainer simulator's KEROSENE_SIM_DUMP=streamdeck output to the offline catalog."""
import json
import sys
from pathlib import Path

pages = {}
def page(key, title):
    return pages.setdefault((key, title), dict(key=key, title=title, rows=[]))

for raw in Path(sys.argv[1]).read_text(encoding="utf-8").splitlines():
    cells = raw.split("\t")
    if cells[0] == "DECKPRESET" and len(cells) >= 5:
        _, key, title, action, *spec = cells
        row = page(key, title)["rows"][-1]
        if row["key"] != action:
            raise ValueError(f"Preset does not follow its row: {action}")
        row["spec"] = spec
        continue
    if len(cells) not in (5, 7) or cells[0] != "DECK":
        continue
    _, key, title, action, label, *target = cells
    row = dict(key=action, label=label)
    if target:
        row.update(target=target[0], targetTitle=target[1])
        page(*target)
    page(key, title)["rows"].append(row)
if not any(p["key"] == "main_menu" and p["rows"] for p in pages.values()):
    raise SystemExit("Missing root menu in simulator output")
Path(sys.argv[2]).write_text(json.dumps(list(pages.values()), ensure_ascii=False, separators=(",",":")),encoding="utf-8")
print(f"{len(pages)} pages, {sum(len(p['rows']) for p in pages.values())} rows")

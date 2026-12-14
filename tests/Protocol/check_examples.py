"""Development check for the public v1 schemas; requires jsonschema."""
import json
from pathlib import Path
from jsonschema import Draft202012Validator

ROOT = Path(__file__).resolve().parents[2]
def schema(kind):
    obj = json.loads((ROOT / "docs/protocol" / f"p2w-v1-{kind}.schema.json").read_text())
    Draft202012Validator.check_schema(obj)
    return Draft202012Validator(obj)

descriptor, report = schema("descriptor"), schema("report")
for name, axes, buttons in (
    ("pedals", [1024, 512], []),
    ("levers", [35], [1, 0]),
    ("replacement", [0, .5], [0]),
):
    header = json.loads((ROOT / "examples/Bridge" / f"{name}.json").read_text())
    descriptor.validate(header)
    report.validate({"Seq": 1, "Axes": axes, "Buttons": buttons})
    assert len(axes) == len(header["Axes"]) and len(buttons) == len(header["Buttons"])
    assert all(a["Min"] <= v <= a["Max"] for a, v in zip(header["Axes"], axes))

valid = {"Version": 1, "Id": "sample", "Axes": [], "Buttons": ["shift"]}
descriptor.validate(valid)
for bad in [
    valid | {"Version": 2},
    valid | {"Id": "bad\n"},
    valid | {"Buttons": []},
    valid | {"Buttons": ["shift", "shift"]},
    valid | {"Rate": 60},
]:
    assert not descriptor.is_valid(bad), bad

frame = {"Seq": 1, "Axes": [], "Buttons": [0]}
report.validate(frame | {"Ms": None})
for patch in [{"Seq": 0}, {"Seq": 2**63}, {"Buttons": [True]}, {"Buttons": [2]}, {"Ms": -1}, {"axes": []}]:
    assert not report.is_valid(frame | patch), patch
print("PASS: P2W v1 canonical schemas, three existing independent descriptors, matched sample lengths/ranges, and invalid examples")

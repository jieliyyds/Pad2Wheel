# Static source review only. Never imports, compiles or executes device code.
from pathlib import Path
import subprocess

BASE = "ba7454a9f1870d6c4813ec99f58b83097b1ead6b"
def get(path, old=False):
    data = subprocess.check_output(["git", "show", BASE + ":" + path]) if old else Path(path).read_bytes()
    return data.decode("utf-8").replace("\r\n", "\n")

expected = {
    ".github/workflows/kp40-host-timing-ci.yml",
    "lab-kp40-raw/deadline_wait.h",
    "lab-kp40-raw/probe.cpp",
    "lab-kp40-raw/stream.h",
    "lab-kp40-raw/stream_win.inc",
    "lab-kp40-raw/shadow_timing_test.cpp",
    "tools/check-kp40-host-timing-source.py",
    "tools/windows-ipc-timer-lab.cpp",
}
actual = set(subprocess.check_output(["git", "diff", "--name-only", BASE, "HEAD"], text=True).splitlines())
assert actual == expected, "unexpected changed file set"
probe = "lab-kp40-raw/probe.cpp"
old, new = get(probe, True), get(probe)
# The entire original preflight, report layout/commands, classification and
# identity definitions before the transport are byte identical after one include.
assert old.split("enum class Io", 1)[0] == new.split("enum class Io", 1)[0].replace('#include "deadline_wait.h"\n', "")
# All of the original downstream entry points and guard/precheck routines
# (including existing diagnostics) remain byte identical.
assert old.split("enum class QueryResult", 1)[1] == new.split("enum class QueryResult", 1)[1]

stream = "lab-kp40-raw/stream.h"
old, new = get(stream, True), get(stream)
new = new.replace("struct QueryCost{double overshoot{},scan{},slots{},retire{},writeInterval{-1};};\n", "")
new = new.replace("QueryCost timing{};", "").replace("bool windowCompleted{};", "")
assert old == new, "state, budgets, motion fitting and gates must remain exact"

win = "lab-kp40-raw/stream_win.inc"
old, new = get(win, True), get(win)
def section(s, start, end):
    return s[s.index(start):s.index(end, s.index(start))]
assert section(old,"queryAttempted=true;","out={")==section(new,"queryAttempted=true;","out={")
assert section(old,"bool Ramp(","bool Capture(")==section(new,"bool Ramp(","bool Capture(")
assert old.split("static bool QuietDuring",1)[1]==new.split("static bool QuietDuring",1)[1]
assert "lastEmptyMs>10" in old and "lastEmptyMs>10" in new
assert '#include "deadline_wait.h"' in get(probe)
assert '#include "../lab-kp40-raw/deadline_wait.h"' in get("tools/windows-ipc-timer-lab.cpp")
assert not Path("lab-kp40-raw/pipe_timing_test.cpp").exists(), "vendor-specific test fixture excluded"
workflow = get(".github/workflows/kp40-host-timing-ci.yml")
assert "'--selftest'" not in workflow and "upload-artifact" not in workflow
print("PASS static boundaries: unchanged original command/classifier/identity, entry, budget/gates, guarded query body; shared generic waiter, no vendor-specific fixture, no upload")

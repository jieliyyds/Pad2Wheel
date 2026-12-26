# Static review only; no device IO.
from pathlib import Path
import subprocess
BASE="d34a894442193eb2fc5ee895c46fad553c40de2b"
def get(path,old=False):
    return (subprocess.check_output(["git","show",BASE+":"+path]) if old else Path(path).read_bytes()).decode("utf-8").replace("\r\n","\n")
def sec(s,a,b):return s[s.index(a):s.index(b,s.index(a))]
p="lab-kp40-raw/probe.cpp";a,b=get(p,True),get(p)
assert sec(a,"static constexpr std::array<unsigned char,16> nib=","enum class Io")==sec(b,"static constexpr std::array<unsigned char,16> nib=","enum class Io")
assert sec(a,"enum class Io","enum class QueryResult")==sec(b,"enum class Io","enum class QueryResult")
assert sec(a,"enum class QueryResult","static void Run()")==sec(b,"enum class QueryResult","static void Run()").replace("KP40V7","KP40V6")
assert sec(a,"    unsigned attempts=0;","    auto finish=")==sec(b,"    unsigned attempts=0;","    auto finish=")
p="lab-kp40-raw/stream_win.inc";a,b=get(p,True),get(p)
assert sec(a,"    bool Query(","    bool Ramp(")==sec(b,"    bool Query(","    bool Ramp(")
p="lab-kp40-raw/stream.h";a,b=get(p,True),get(p)
assert sec(a,"struct Budget","struct Leg")==sec(b,"struct Budget","struct Leg")
assert sec(a,"struct Leg","struct PedalResult")==sec(b,"struct Leg","struct PedalResult")
assert "p.overlapQualified&&p.ltMiddle" in b
for x in ("lab-kp40-raw/deadline_wait.h","lab-kp40-raw/preflight.h","lab-kp40-raw/passive_pedals.h"):
    assert get(x,True)==get(x)
w=get(".github/workflows/kp40-v7-calibration-ci.yml")
fixture=get("tools/preview_gui_fixture.cpp")
assert "'lab/kp40-v7-calibration-candidate'" in w and "'--selftest'" not in w
assert "portable_capture_test.cpp" in w and "preview_gui_fixture.cpp" in w and "--verify-entry-no-device" in w
assert "path: artifacts/KP40-SixAxis-Diagnostic-V7.exe" in w and "upload-artifact" in w
assert "#define KP40_INTERNAL_PREVIEW_UI_FIXTURE" in fixture and "#define KP40_INTERNAL_PREVIEW_UI_FIXTURE" not in get("lab-kp40-raw/probe.cpp")
assert "候选角度，油刹并行仍在验证" in get("lab-kp40-raw/probe.cpp")
assert "原生油刹并行最终判定（与候选角度显示分开）" in get("lab-kp40-raw/stream_win.inc")
expected={".github/workflows/kp40-v7-calibration-ci.yml","lab-kp40-raw/README.md","lab-kp40-raw/capture_flow.h",
          "lab-kp40-raw/portable_capture_test.cpp","lab-kp40-raw/probe.cpp","lab-kp40-raw/stream.h","lab-kp40-raw/stream_win.inc",
          "tools/check-kp40-v7-source.py","tools/preview_gui_fixture.cpp"}
changed=set(subprocess.check_output(["git","diff","--name-only",BASE,"HEAD"],text=True).splitlines())
assert changed==expected,"unexpected V7 file scope"
print("PASS V7 immutable original native IO, command/classifier/identity/precheck, safety query cadence, budget, ramp and physics Fit/CheckOld; V7 host-only flow and visual preview")

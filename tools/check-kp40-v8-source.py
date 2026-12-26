# Static scope check. No I/O with hardware, no device frames executed.
from pathlib import Path
import subprocess
BASE="5177cc70b93efa783438735ba34c0b3e42d2e641"
def get(path,old=False):
    return (subprocess.check_output(["git","show",BASE+":"+path]) if old else Path(path).read_bytes()).decode("utf-8").replace("\r\n","\n")
def part(s,a,b): return s[s.index(a):s.index(b,s.index(a))]
p="lab-kp40-raw/probe.cpp";a,b=get(p,True),get(p)
# All request/classification/identity functions are identical, except Fail
# invalidates the UI immediately. No rule/threshold or topology code changes.
x="static constexpr std::array<unsigned char,16> nib="
y="using kp40_preflight::AxisStats;"
assert part(a,x,y)==part(b,x,y).replace("PreviewOff();lastGate=reason;","lastGate=reason;")
assert part(a,"enum class Io","static bool CollectIndependentPedals(")==part(b,"enum class Io","static bool CollectIndependentPedals(")
p="lab-kp40-raw/stream_win.inc";a,b=get(p,True),get(p)
norm=b.replace("    kp40_v5::Vec quietFlat{};\n","").replace("budget.Stop();PreviewOff();return Fail(why);","budget.Stop();return Fail(why);").replace("    kp40_v7::QuietReference QuietReference() const{return quietReference;}\n    kp40_v5::Vec QuietFlat() const{return quietFlat;}\n","").replace("out={now,now-start,sample,pad.bLeftTrigger,pad.bRightTrigger,packet,cost,pad.sThumbLX};\n          PreviewOrdinary(pad, QpcMs());return true;","out={now,now-start,sample,pad.bLeftTrigger,pad.bRightTrigger,packet,cost};return true;").replace("quietReference.Establish(block);quietFlat=block.Mean(false);","quietReference.Establish(block);")
assert a==norm,"native stream/queries/hard guards not byte-identical after removing preview telemetry"
p="lab-kp40-raw/stream.h";assert get(p,True)==get(p).replace("QueryCost timing{};int lx{};","QueryCost timing{};")
for x in ("lab-kp40-raw/deadline_wait.h","lab-kp40-raw/preflight.h","lab-kp40-raw/passive_pedals.h","lab-kp40-raw/capture_flow.h"):
    assert get(x,True)==get(x)
w=get(".github/workflows/kp40-v8-short-ci.yml")
fixture=get("tools/preview_v8_gui_fixture.cpp")
assert "'lab/kp40-v8-short-candidate'" in w and "'--selftest'" not in w
assert "portable_v8_test.cpp" in w and "preview_v8_gui_fixture.cpp" in w and "--verify-entry-no-device" in w
assert "path: artifacts/KP40-Steering-Diagnostic-V8.exe" in w and "upload-artifact" in w
assert "#define KP40_INTERNAL_PREVIEW_UI_FIXTURE" in fixture and "#define KP40_INTERNAL_PREVIEW_UI_FIXTURE" not in get("lab-kp40-raw/probe.cpp")
print("PASS V8 immutable native protocol, I/O, identity, hard limits, original Fit/CheckOld and ramp; only host input/candidate visual evidence changed")

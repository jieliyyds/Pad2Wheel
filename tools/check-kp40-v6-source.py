# Static preservation check: never executes actual device communication.
from pathlib import Path
import subprocess
BASE = "bd938117772fddce974435dc7442a387a7a9bc72"
def get(p,old=False):
    return (subprocess.check_output(["git","show",BASE+":"+p]) if old else Path(p).read_bytes()).decode("utf-8").replace("\r\n","\n")
def sec(s,a,b):
    start=s.index(a);return s[start:s.index(b,start)]
p="lab-kp40-raw/probe.cpp";old,new=get(p,True),get(p)
# Request, classifier, descriptors, exact device mapping / gate and passive
# preflight stay unchanged. None of this code is called here.
assert sec(old,"static constexpr std::array<unsigned char,16> nib=","enum class Io")==sec(new,"static constexpr std::array<unsigned char,16> nib=","enum class Io")
assert sec(old,"enum class Io","enum class QueryResult")==sec(new,"enum class Io","enum class QueryResult")
assert sec(old,"enum class QueryResult","static void Run()")==sec(new,"enum class QueryResult","// Native coverage failure")
assert sec(old,"    unsigned attempts=0;","    auto finish=")==sec(new,"    unsigned attempts=0;","    auto finish=")
assert "auto io=Transfer" not in sec(new,"static bool PassiveInputGuard","static void Run()")
assert "CreateFile" not in sec(new,"static bool PassiveInputGuard","static void Run()")
assert "Transfer(" not in sec(new,"static bool PassiveInputGuard","static void Run()")
assert "SingleSlot(" in sec(new,"static bool PassiveInputGuard","static void Run()")
assert "BusyPrograms(" in sec(new,"static bool PassiveInputGuard","static void Run()")
assert "Recheck(id)" in sec(new,"static bool PassiveInputGuard","static void Run()")
p="lab-kp40-raw/stream.h";old,new=get(p,True),get(p)
assert old==new.replace(",writeCompletion{},sinceLastWriteComplete{-1}",""),"old limits, gates and formulas must be unchanged"
p="lab-kp40-raw/stream_win.inc";old,new=get(p,True),get(p)
# Existing write call and full-write requirement are literally unchanged; the
# new conservative time check follows retirement, before any subsequent request.
assert sec(old,"        DWORD n{};auto data=Request();","        for(unsigned reads=")==sec(new,"        DWORD n{};auto data=Request();","        const double completed")
assert sec(old,"        for(unsigned reads=","    bool Ramp(")==sec(new,"        for(unsigned reads=","    bool Ramp(")
assert sec(old,"    bool Capture(","    void Totals(")==sec(new,"    bool Capture(","    void Totals(")
assert old.split("static bool QuietDuring",1)[1]==new.split("static bool QuietDuring",1)[1]
assert "HostWriteAllowed" in new and "WallBudgetOpen" in new and "FinalCoverageOnly" in new
assert not Path("lab-kp40-raw/pipe_timing_test.cpp").exists()
w=get(".github/workflows/kp40-v6-once-ci.yml")
assert "'--selftest'" not in w and "portable_passive_test.cpp" in w
assert "path: artifacts/KP40-SixAxis-Diagnostic-V6.exe" in w and "uses: actions/upload-artifact@" in w
expected={".github/workflows/kp40-v6-once-ci.yml","lab-kp40-raw/README.md","lab-kp40-raw/deadline_wait.h",
    "lab-kp40-raw/probe.cpp","lab-kp40-raw/stream.h","lab-kp40-raw/stream_win.inc","lab-kp40-raw/passive_pedals.h",
    "lab-kp40-raw/portable_passive_test.cpp","tools/windows-ipc-timer-lab.cpp","tools/check-kp40-v6-source.py"}
changed=set(subprocess.check_output(["git","diff","--name-only",BASE,"HEAD"],text=True).splitlines())
assert changed==expected,"unexpected change scope"
print("PASS V6 original frame/classifier, I/O retirement, preflight, identity, query/write/read body, native capture and all hard gates unchanged; passive no native write, single EXE workflow")

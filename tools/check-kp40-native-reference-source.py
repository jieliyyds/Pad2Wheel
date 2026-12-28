import pathlib, re, subprocess
root=pathlib.Path(__file__).resolve().parents[1]
base="94899ad3748df61d55f035075f8d98991a173228"
def old(name):return subprocess.check_output(["git","show",base+":"+name],cwd=root).decode()
def current(name):return (root/name).read_text(encoding="utf-8")
def same(name):
    assert old(name).replace("\r\n","\n")==current(name),name
for p in ("lab-kp40-raw/stream.h","lab-kp40-raw/capture_flow.h","lab-kp40-raw/v8_flow.h","lab-kp40-raw/preflight.h","lab-kp40-raw/deadline_wait.h"):
    same(p)
stream=current("lab-kp40-raw/stream_win.inc")
assert re.sub(r"#ifdef KP40_REFERENCE_CAPTURE_INTERNAL\n.*?#endif\n","",stream,flags=re.S)==old("lab-kp40-raw/stream_win.inc").replace("\r\n","\n")
probe=current("lab-kp40-raw/probe.cpp")
def decoder(p):return p[p.index("static Report Request()"):p.index("struct Identity{")]
assert decoder(probe)==decoder(old("lab-kp40-raw/probe.cpp"))
ref=current("lab-kp40-raw/native_reference_capture_win.inc")
assert ref.count("stream.Query(")==1 and "stream.Query(MinPeriodMs,55," in ref
assert "Transfer(" not in ref and "WriteFile(" not in ref
assert "if(!args||wcscmp(args,L\"--internal-kp40-reference-capture\")!=0)return 93;" in probe
assert "stream.reference.Log(log" in probe and "stream.budget.Stop();" in probe
assert "hardware_qualified\":False" in current("tools/kp40-reference-validate.py")
print("PASS: original request/decoder, transport and guard unchanged; internal compile-only route and hard-disabled qualification.")

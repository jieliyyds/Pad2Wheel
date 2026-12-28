import importlib.util,pathlib
root=pathlib.Path(__file__).parent
def load(name,path):
    s=importlib.util.spec_from_file_location(name,root/path);m=importlib.util.module_from_spec(s);s.loader.exec_module(m);return m
base=load("base","test-kp40-reference-validator.py")
player=load("player","kp40-approximate-player-analyze.py")
base.m.DUR=player.DUR;base.m.HOLD=player.HOLD
base.m.ENDPOINTS={0:(0,0,0),2:(90,0,0),4:(450,0,0),6:(0,0,0),8:(-90,0,0),10:(-450,0,0),12:(0,0,0)}
r,_,_=base.fixture()
r=r.replace("\nKP40REF_PHASE,0,","\n"+player.MARK+"\nKP40REF_PHASE,0,",1)
a=player.analyze(r)
assert a["trace_complete"] and not a["hardware_qualified"] and "gyro_raw_count_seconds" in a["phase_raw_summary"][3],a
partial=player.analyze(r.replace(",PASS\n",",static_acc_span\n",1))
assert not partial["trace_complete"] and partial["phase_raw_summary"] and not partial["hardware_qualified"],partial
assert not player.analyze(r.replace(player.MARK,""))["trace_complete"]
print("PASS: approximate 13-stage rolling plan, raw integrals/partial report only, never physical qualification.")

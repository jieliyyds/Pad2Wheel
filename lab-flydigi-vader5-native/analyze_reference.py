#!/usr/bin/env python3
"""Review one Vader5 reference report. Host-timed estimates, not 900° certification."""
import argparse
import csv
import json
import math
import statistics
import sys
from pathlib import Path

FIELDS = ("g17", "g19", "g21")
ANGLE = {1:90, 2:-90, 3:-90, 4:90, 5:450, 6:-450, 7:-450, 8:450}
REF = (1,2,3,4)
HELD_OUT = (5,6,7,8)
NOMINAL_COUNTS_PER_DEG_S = 16.384
MAX_HOST_GAP = 0.025

def norm(v):
    return math.sqrt(sum(x*x for x in v))

def dot(a, b):
    return sum(x*y for x,y in zip(a,b))

def load_report(text):
    # No user-identifying fields, no automatic exports.
    lines = text.splitlines()
    if not lines or not lines[0].startswith("# P2W Vader5 Native Reference v1"):
        raise ValueError("not a captured combined reference report; review its summary instead")
    meta = dict(x.strip().split("=",1) for x in lines[1].lstrip("# ").split(";"))
    hz = int(meta["qpc_hz"])
    if hz <= 0:
        raise ValueError("invalid QPC frequency")
    if "# SUMMARY_BEGIN" not in lines or "# SUMMARY_END" not in lines:
        raise ValueError("missing complete final summary; inspect partial report, don't certify")
    data = lines[lines.index(next(x for x in lines if x.startswith("event,phase,"))):lines.index("# SUMMARY_BEGIN")]
    rows = []
    previous = -1
    for raw in csv.DictReader(data):
        if None in raw or raw.get("phase") is None:
            raise ValueError("malformed CSV row")
        phase = int(raw["phase"])
        tick = int(raw["qpc_ticks"])
        us = int(raw["host_us"])
        if not 0 <= phase <= 15 or tick < previous or tick < 0 or abs(tick*1e6/hz-us) > 2:
            raise ValueError("nonmonotonic or inconsistent host clock")
        previous = tick
        t = tick/hz
        event = raw["event"]
        item = {"event":event,"phase":phase,"t":t}
        if event=="frame":
            item.update(g=tuple(int(raw[k]) for k in FIELDS),
                        quality=int(raw["quality"]), frozen=bool(int(raw["frozen_nonzero"])),
                        same=bool(int(raw["gyro_unchanged"])))
            if not 0<=item["quality"]<=7 or any(not -32768<=v<=32767 for v in item["g"]):
                raise ValueError("invalid sample range")
        rows.append(item)
    return meta,rows

def analyze(text):
    meta, rows = load_report(text)
    phases = {}
    open_phase = None
    for r in rows:
        p,e,t=r["phase"],r["event"],r["t"]
        if e=="begin":
            if open_phase is not None or p in phases:
                raise ValueError("duplicate/overlapping phase")
            phases[p]={"start":t,"frames":[],"malformed":0,"other":0}
            open_phase=p
        elif e=="end":
            if p!=open_phase:
                raise ValueError("phase boundary mismatch")
            phases[p]["end"]=t
            open_phase=None
        elif e in ("renew_begin","renew_end"):
            if open_phase is not None:
                raise ValueError("session control during physical phase")
        elif e in ("frame","malformed","other"):
            if p!=open_phase:
                raise ValueError("frame or event outside phase")
            if e=="frame": phases[p]["frames"].append(r)
            else: phases[p][e]+=1
        else:
            raise ValueError("unknown event "+e)
    incomplete = [p for p in range(16) if p not in phases or "end" not in phases[p]]
    out={"firmware_bcd":meta["fw_bcd"],"receiver_fw_bcd":meta["receiver_fw_bcd"],
         "clock":"host QPC only; not sensor timestamps",
         "incomplete_phases":incomplete,"status":"INSUFFICIENT_REFERENCE",
         "physical_certification":False}
    if incomplete:
        return out
    def clean(r):
        return not r["quality"] and not r["frozen"]
    def static_window(p):
        d=phases[p]
        return [r["g"] for r in d["frames"] if clean(r) and r["t"] >= d["start"]+2]
    a,b=static_window(0),static_window(14)
    if len(a)<20 or len(b)<20:
        out["reason"]="not enough clean static samples"
        return out
    bias=tuple(statistics.median(row[i] for row in a) for i in range(3))
    final_bias=tuple(statistics.median(row[i] for row in b) for i in range(3))
    residuals=sorted(norm(tuple(x-y for x,y in zip(row,bias))) for row in a)
    p95=residuals[max(0, math.ceil(len(residuals)*.95)-1)]
    out.update(initial_bias=bias,final_bias=final_bias,initial_static_p95_counts=p95,
               static_drift_counts=norm(tuple(x-y for x,y in zip(final_bias,bias))))
    metrics={}
    vectors={}
    for p in ANGLE:
        d=phases[p]
        f=d["frames"]
        total=d["end"]-d["start"]
        if total<=0 or len(f)<20:
            out["reason"]="insufficient motion phase "+str(p)
            return out
        v=[0.,0.,0.]
        used=0.
        maxgap=0.
        for x,y in zip(f,f[1:]):
            dt=y["t"]-x["t"]
            maxgap=max(maxgap,dt)
            if dt <= 0 or dt>MAX_HOST_GAP or not clean(x) or not clean(y):
                continue # never bridge invalid state or missing timing
            for i in range(3):
                v[i]+=(0.5*(x["g"][i]+y["g"][i])-bias[i])*dt
            used+=dt
        vectors[p]=v
        metrics[p]={"target_degrees":ANGLE[p],"frames":len(f),"invalid":sum(not clean(x) for x in f),
                    "gyro_unchanged":sum(x["same"] for x in f),
                    "max_host_gap_s":maxgap,"observed_fraction":used/total,
                    "malformed":d["malformed"],"raw_count_seconds":v}
    out["phase_metrics"]=metrics
    dir_vector=[sum((1 if ANGLE[p]>0 else -1)*vectors[p][i] for p in REF)/4 for i in range(3)]
    direction_norm=norm(dir_vector)
    if direction_norm<90:
        out["reason"]="90-degree references do not identify stable physical axis"
        return out
    axis=[v/direction_norm for v in dir_vector]
    scale=statistics.median(abs(dot(vectors[p],axis))/90 for p in REF)
    if scale<=0:
        return out
    for p in ANGLE:
        m=metrics[p]
        estimate=dot(vectors[p],axis)/scale
        m["estimated_degrees"]=estimate
        m["error_degrees"]=estimate-ANGLE[p]
        mag=norm(vectors[p])
        m["off_axis_fraction"]=norm([vectors[p][i]-axis[i]*dot(vectors[p],axis) for i in range(3)])/max(mag,1)
    out.update(wheel_axis_raw=axis,fit_counts_per_deg_s=scale,
               nominal_reference_counts_per_deg_s=NOMINAL_COUNTS_PER_DEG_S)
    integrity=all(m["observed_fraction"]>=.98 and m["invalid"]==0 and not m["malformed"] and m["off_axis_fraction"]<=.25 for m in metrics.values())
    stable=p95<=32 and out["static_drift_counts"]<=16.384
    scale_agree=abs(scale/NOMINAL_COUNTS_PER_DEG_S-1)<=.15
    ref_agree=all(abs(metrics[p]["error_degrees"])<=12 for p in REF)
    held_agree=all(abs(metrics[p]["error_degrees"])<=45 for p in HELD_OUT)
    closure={str(p):metrics[p]["estimated_degrees"]+metrics[p+1]["estimated_degrees"] for p in (1,3,5,7)}
    out["return_to_center_degrees"]=closure
    closes=all(abs(x)<=25 for x in closure.values())
    out["checks"]={"integrity":integrity,"static_stability":stable,"scale_agreement":scale_agree,"reference_consistency":ref_agree,"held_out_agreement":held_agree,"return_to_center":closes}
    if all(out["checks"].values()):
        out["status"]="CONSISTENT_HOST_TIMED_MANUAL_REFERENCE_ONLY"
    out["warning"]="Manual 90/450 instructions are not independently observed; this result must not be advertised as verified physical 900° or game compatibility."
    return out

def selftest():
    header="# P2W Vader5 Native Reference v1\n# fw_bcd=7154;receiver_fw_bcd=467;connection=2;strict_checksum=0;qpc_hz=1000000\n"
    header+="event,phase,qpc_ticks,host_us,len,quality,g17,g19,g21,a23,a25,a27,lt,rt,counter29,flags30,crc31,checksum_match,frozen_nonzero,gyro_unchanged,buttons\n"
    rows=[]
    tick=0
    for p in range(16):
        dur=800 if p in HELD_OUT else 500
        if p in (0,14):dur=400
        rows.append(f"begin,{p},{tick},{tick},0,"+",".join([""]*15))
        for i in range(1,dur):
            at=tick+i*10000
            angle=ANGLE.get(p,0)
            speed=0
            if 50<=i<150 and p in REF:speed=angle
            if 50<=i<550 and p in HELD_OUT:speed=angle/5
            val=round(speed*NOMINAL_COUNTS_PER_DEG_S)
            rows.append(f"frame,{p},{at},{at},33,0,{val},0,1,0,0,4096,0,0,0,0,0,0,0,0,0")
        tick+=dur*10000
        rows.append(f"end,{p},{tick},{tick},0,"+",".join([""]*15))
    text=header+"\n".join(rows)+"\n# SUMMARY_BEGIN\nsynthetic\n# SUMMARY_END\n"
    result=analyze(text)
    assert result["status"]=="CONSISTENT_HOST_TIMED_MANUAL_REFERENCE_ONLY",result
    assert not result["physical_certification"]
    # Inject modern bad frame in held-out phase, must refuse reference.
    corrupt=text.replace("frame,5,", "frame,5,",1).splitlines()
    first=next(i for i,line in enumerate(corrupt) if line.startswith("frame,5,"))
    cols=corrupt[first].split(",");cols[5]="3";corrupt[first]=",".join(cols)
    assert analyze("\n".join(corrupt))["status"]=="INSUFFICIENT_REFERENCE"
    print("PASS host-timed 90 calibration, independent 450 and bad-frame rejection (synthetic only)")

if __name__ == "__main__":
    p=argparse.ArgumentParser()
    p.add_argument("report",nargs="?")
    p.add_argument("--selftest",action="store_true")
    a=p.parse_args()
    if a.selftest:selftest()
    elif a.report:print(json.dumps(analyze(Path(a.report).read_text(encoding="utf-8-sig")),ensure_ascii=False,indent=2))
    else:p.error("report or --selftest is required")

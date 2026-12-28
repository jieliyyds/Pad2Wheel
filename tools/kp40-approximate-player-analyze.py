"""Analyze one approximate player roll evidence report. Never qualify physical 900."""
import argparse, importlib.util, json, pathlib, statistics
spec=importlib.util.spec_from_file_location("raw",pathlib.Path(__file__).with_name("kp40-reference-validate.py"))
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
DUR=[2300,2500,2300,6500,2300,4000,2300,2500,2300,6500,2300,4000,10000]
HOLD=set(range(0,len(DUR),2))
MARK="KP40REF_PLAN,approx_roll_v1,operator_cues_are_not_measured_angles"
def analyze(report):
    result={"hardware_qualified":False,"native_driving":"blocked","angle_reference":"approximate_player_cues_not_measurements","device_sequence":"absent","device_clock":"absent","trace_complete":False}
    try:
        lines=report.splitlines()
        m.need(lines.count(MARK)==1,"missing_approximate_plan")
        clean="\n".join(l for l in lines if l!=MARK)
        m.DUR=DUR;m.HOLD=HOLD
        rows,phases,count,origin=m.parse(clean)
        result["host_origin_qpc_ms"]=origin
        result["raw_rows"]=len(rows)
        result["phase_status"]={i:p[3] for i,p in phases.items()}
        summaries={}
        for i in range(len(DUR)):
            x=[s for s in rows if s["p"]==i]
            if not x:continue
            summaries[i]={"rows":len(x),"host_coverage_ms":round(x[-1]["r"]-x[0]["r"],3),"raw_gyro_span":[m.span(x,j) for j in range(3)],"raw_acc_span":[m.span(x,j) for j in range(3,6)]}
            # Compare only anonymous raw values and host-time integrals.
            # The intended paper target is not a measured angle; infer no SI.
            if i not in HOLD and i-1 in summaries:
                b=[s for s in rows if s["p"]==i-1];a=[s for s in rows if s["p"]==i+1]
                if len(b)>30 and len(a)>30:
                    bias=[(statistics.median(s["raw"][j] for s in b[-30:])+statistics.median(s["raw"][j] for s in a[-30:]))/2 for j in range(3)]
                    if m.gap(x)<=55:
                        summaries[i]["gyro_raw_count_seconds"]=[round(sum(((u["raw"][j]+v["raw"][j])*0.5-bias[j])*(v["r"]-u["r"])/1000 for u,v in zip(x,x[1:])),3) for j in range(3)]
        result["phase_raw_summary"]=summaries
        active,motion,stats=m.structure(rows,phases,count);result.update(stats);result["trace_complete"]=True
        result["reason"]="approximate_cues_only_separate_independent_reference_needed"
    except (m.EvidenceError,ValueError,KeyError,TypeError,IndexError,OverflowError) as e:
        result["reason"]=str(e)
    return result
def main():
    p=argparse.ArgumentParser();p.add_argument("report");a=p.parse_args();b=pathlib.Path(a.report).read_bytes()
    print(json.dumps(analyze(b.decode("utf-16" if b.startswith((b"\xff\xfe",b"\xfe\xff")) else "utf-8-sig")),ensure_ascii=False,indent=2))
if __name__=="__main__":main()

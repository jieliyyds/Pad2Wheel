"""Offline-only anonymous KP40 0x35 report parser. No I/O to hardware/network."""
import argparse, csv, io, itertools, json, math, pathlib, statistics
DUR = [1800,2000,1600,1500,1600,4500,1600,3500,1600,2000,1600,6000,1600,3500,1600,1500,1600,3000,1600,1500,1600,1200,1600,1200,1600]
HOLD = set(range(0,len(DUR),2))
assert sum(DUR)==52400 and 79+sum((d+124)//25+1 for d in DUR)==2300
RAMP = [(-1,3,2500,150),(-2,6,250,150),(-3,8,100,90),(-4,12,50,50),(-5,50,25,55)]
ENDPOINTS = {0:(0,0,0),2:(90,0,0),4:(180,0,0),6:(450,0,0),8:(0,0,0),
 10:(-90,0,0),12:(-450,0,0),14:(0,0,0),16:(0,90,0),18:(0,-90,0),20:(0,0,0),
 22:(0,0,90),24:(0,0,0)}
HOLDOUT = {5,6,7,8,11,12,13,14}
EPS = .00001
class EvidenceError(ValueError): pass
def need(ok, why):
    if not ok: raise EvidenceError(why)
def finite(s):
    v=float(s);need(math.isfinite(v),"nonfinite");return v
def parse(text):
    lines=[x.strip() for x in text.splitlines() if x.startswith("KP40REF_")]
    need(len(lines)>3 and len(lines)<=2400,"missing_or_oversized_reference_section")
    data=list(csv.reader(lines));h=data[0];need(len(h)==6 and h[:2]==["KP40REF_BEGIN","1"],"bad_header")
    attempts,writes,replies,closed=map(int,h[2:]);need(0<=replies<=writes<=attempts<=2360 and closed in (0,1),"bad_counters")
    need(len(data[1])==5 and data[1][:2]==["KP40REF_CLOCK","host_relative_ms"] and data[1][2].startswith("host_origin_qpc_ms=") and data[1][3:]==["device_sample_sequence=absent","device_sample_timestamp=absent"],"unexpected_clock_claim")
    origin=finite(data[1][2].split("=",1)[1]);need(origin>=0,"host_clock_origin_missing")
    rows=[];phases={};mode=None
    for a in data[2:-1]:
        if a[0]=="KP40REF_PHASE":
            need(len(a)==6,"phase_schema");i=int(a[1])
            need(i==len(phases) and 0<=i<len(DUR),"phase_order")
            phases[i]=(*map(finite,a[2:5]),a[5]);continue
        need(a[0]=="KP40REF_ROW" and len(a)==16,"row_schema")
        ordinal,phase,m=map(int,a[1:4]);t,w,r=map(finite,a[4:7]);raw=tuple(map(int,a[7:13]));dupe=int(a[13])
        need(a[14:]==["",""],"unknown_device_counter_or_timestamp_must_remain_blank")
        need(ordinal==len(rows)+1 and -5<=phase<len(DUR) and m in (1,2,3,4),"host_ordinal_phase_mode")
        mode=m if mode is None else mode;need(m==mode,"mode_changed")
        need(-EPS<=t<=w<=r<120000 and 0<=dupe<=1,"host_clock_order")
        need(all(-32768<=x<=32767 for x in raw) and any(raw),"raw_invalid")
        if rows:
            prev=rows[-1]
            need(t-prev["w"]>=25-EPS and r>prev["r"],"retirement_minimum_or_clock")
            need(dupe==(raw==prev["raw"]),"duplicate_flag_wrong")
        else: need(abs(t)<=EPS and not dupe,"origin_or_duplicate")
        rows.append(dict(i=ordinal,p=phase,t=t,w=w,r=r,raw=raw,dupe=dupe))
    need(data[-1]==["KP40REF_END",str(len(rows)),str(len(phases))] and len(rows)==replies,"end_counts")
    return rows,phases,(attempts,writes,replies,closed),origin
def span(samples,j):
    return max(s["raw"][j] for s in samples)-min(s["raw"][j] for s in samples)
def gap(samples):
    return max((b["r"]-a["r"] for a,b in zip(samples,samples[1:])),default=0)
def continuous(samples,count,cover):
    return len(samples)>=count and samples[-1]["r"]-samples[0]["r"]>=cover and gap(samples)<=55+EPS
def minwindow(samples,begin,end):
    slots=[begin,end-1250]+[s["r"]+EPS for s in samples if begin<=s["r"]+EPS<=end-1250]
    return min(sum(t<=s["r"]<t+1250 for s in samples) for t in slots)
def terminal(samples,ack,observed):
    starts=[s["r"] for s in samples if ack<=s["r"]<=observed-1300]
    need(starts,"static_too_short")
    a=starts[-1];return [s for s in samples if s["r"]>=a],a,a+1300
def norm(v):return math.sqrt(sum(x*x for x in v))
def mean(v):return sum(v)/len(v)
def structure(rows,phases,counters):
    need(counters[0]==counters[1]==counters[2] and counters[3]==1,"partial_or_close_unconfirmed")
    need(len(phases)==len(DUR),"missing_reference_phase")
    # all accepted replies, including ramp and pre-cue, are retained
    expected=[id for id,_,_,_ in RAMP]+list(range(len(DUR)))
    seen=list(dict.fromkeys(s["p"] for s in rows))
    need(seen==expected and all(a["p"]==b["p"] or expected.index(b["p"])==expected.index(a["p"])+1 for a,b in zip(rows,rows[1:])),"phase_row_order")
    for ident,n,period,deadline in RAMP:
        x=[s for s in rows if s["p"]==ident]
        need(len(x)==n and all(s["r"]-s["t"]<=deadline+EPS for s in x),"ramp_reply_count_or_deadline")
        need(all(b["t"]-a["t"]>=period-EPS for a,b in zip(x,x[1:])),"ramp_period")
        cover=x[-1]["r"]-x[0]["r"]
        if ident==-5:need(continuous(x,30,700) and cover<=1950+EPS,"ramp_final_coverage")
        else:need(cover>=(n-1)*period-150-EPS and gap(x)<=period+150+EPS,"ramp_coverage")
    flat=[s for s in rows if s["p"]==-5]
    gyro_limit=max(16,8*max(span(flat,j) for j in range(3)))
    acc_limit=max(64,8*max(span(flat,j) for j in range(3,6)))
    motion=[s for s in rows if s["p"]>=0]
    need(gap(motion)<=55+EPS and all(s["r"]-s["t"]<=55+EPS for s in motion),"reference_host_gap_or_reply_deadline")
    duplicate_start=motion[0]["r"];longest=0
    for a,b in zip(motion,motion[1:]):
        if a["raw"]!=b["raw"]:duplicate_start=b["r"]
        longest=max(longest,b["r"]-duplicate_start)
    need(longest<250-EPS,"frozen_or_indistinguishable_cache")
    need(all(all(abs(s["raw"][j])<30000 for j in range(3)) and all(-32768<s["raw"][j]<32767 for j in range(3,6)) for s in motion),"raw_saturation")
    active={}
    for i,d in enumerate(DUR):
        ack,end,obs,status=phases[i]
        need(status=="PASS",f"phase_{i}:{status}")
        need(0<=ack<end<=obs and abs(end-ack-d)<=EPS and (not i or ack>=phases[i-1][2]),"phase_cue_clock")
        x=[s for s in motion if s["p"]==i and ack<=s["r"]<=end]
        need(x and x[0]["r"]-ack<=55+EPS and obs-x[-1]["r"]<=55+EPS and continuous(x,30,700),f"phase_{i}:count_edge_or_gap")
        if i in HOLD:
            term,a,b=terminal(x,ack,obs)
            need(continuous(term,30,700) and minwindow(term,a,b)>=30 and sum(b-450<=s["r"]<b for s in term)>=9,f"phase_{i}:static_1250ms_count_or_tail")
            need(all(span(term,j)<=gyro_limit for j in range(3)),f"phase_{i}:static_gyro_span")
            need(all(span(term,j)<=acc_limit for j in range(3,6)),f"phase_{i}:static_acc_span")
        active[i]=x
    return active,motion,{"raw_rows":len(rows),"same_six_field_transitions":sum(s["dupe"] for s in rows),"longest_identical_reference_ms":round(longest,3),"host_max_reference_gap_ms":round(gap(motion),3)}
REF_FIELDS="ref_ms roll_deg pitch_deg yaw_deg wx_dps wy_dps wz_dps ax_g ay_g az_g".split()
def load_ref(text,proof,origin):
    # This assertion is not cryptographic validation: independent reference
    # calibration/time alignment must be reviewed by the developer.
    need(proof.get("independent_mechanical_reference") is True and proof.get("clock_aligned_to_report_origin") is True and
      isinstance(proof.get("reference_description"),str) and proof["reference_description"].strip() and
      abs(finite(proof.get("host_origin_qpc_ms",float("inf")))-origin)<=.001 and
      0<=finite(proof.get("alignment_uncertainty_ms",float("inf")))<=10,"reference_qualification_missing")
    rr=csv.DictReader(io.StringIO(text));need(rr.fieldnames==REF_FIELDS,"reference_schema")
    rows=[tuple(finite(r[k]) for k in REF_FIELDS) for r in rr]
    need(30<=len(rows)<=20000 and all(0<b[0]-a[0]<=20 for a,b in zip(rows,rows[1:])),"reference_clock_or_cadence")
    return rows
def nearest(samples,refs):
    import bisect
    times=[r[0] for r in refs];out=[]
    for s in samples:
        i=bisect.bisect_left(times,s["r"]);c=refs[max(0,i-1):min(len(refs),i+1)]
        r=min(c,key=lambda q:abs(q[0]-s["r"]));need(abs(r[0]-s["r"])<=10+EPS,"reference_alignment_gap")
        out.append((s,r))
    return out
def linfit(x,y):
    mx,my=mean(x),mean(y);var=sum((v-mx)**2 for v in x);need(var>1e-6,"unexcited_reference_axis")
    q=sum((a-mx)*(b-my) for a,b in zip(x,y))/var;return q,my-q*mx
def permutation_det(p,s):
    inv=sum(p[i]>p[j] for i in range(3) for j in range(i+1,3));return (-1 if inv%2 else 1)*math.prod(s)
def fit_and_holdout(active,motion,refs):
    pairs={i:nearest(x,refs) for i,x in active.items()}
    for i,target in ENDPOINTS.items():
        # independently known full unwrapped angle and stillness at endpoint
        terminal_pairs=[(s,r) for s,r in pairs[i] if s["r"]>=pairs[i][-1][0]["r"]-1000]
        need(terminal_pairs and all(norm(tuple(r[j+1]-target[j] for j in range(3)))<=3 and norm(r[4:7])<=8 for s,r in terminal_pairs),f"reference_endpoint_{i}_not_confirmed")
    for i in (1,3,5,9,11):
        peak=max(abs(r[6]) for s,r in pairs[i]);need(15<=peak<=100,f"reference_slow_roll_{i}")
    for i in (7,13):
        peak=max(abs(r[6]) for s,r in pairs[i]);need(100<peak<=250,f"reference_fast_roll_{i}")
    train=[z for i,x in pairs.items() if i not in HOLDOUT for z in x]
    static=[z for i,x in pairs.items() if i in HOLD and i not in HOLDOUT for z in x]
    # 24 proper common signed permutations, linear calibration only against
    # independently known reference; multi-turn transitions excluded from fit.
    fits=[]
    for p in itertools.permutations(range(3)):
      for signs in itertools.product((-1,1),repeat=3):
        if permutation_det(p,signs)!=1:continue
        try:
            axes=[];scores=[]
            for j in range(3):
                a_scale,a_bias=linfit([r[7+j]*signs[j] for s,r in static],[s["raw"][3+p[j]] for s,r in static])
                g_scale,g_bias=linfit([r[4+j]*signs[j] for s,r in train],[s["raw"][p[j]] for s,r in train])
                need(500<=a_scale<=30000 and .1<=g_scale<=3000,"fit_scale_sign_or_bounds")
                axes.append((g_scale,g_bias,a_scale,a_bias))
                scores.append(mean([(signs[j]*(s["raw"][3+p[j]]-a_bias)/a_scale-r[7+j])**2 for s,r in static]))
                scores.append(mean([(signs[j]*(s["raw"][p[j]]-g_bias)/g_scale-r[4+j])**2/10000 for s,r in train]))
            fits.append((sum(scores),p,signs,axes))
        except EvidenceError:pass
    need(fits,"no_proper_signed_permutation")
    fits.sort(key=lambda z:z[0]);score,p,signs,axes=fits[0]
    need(score<.05 and (len(fits)==1 or fits[1][0]>max(.005,score*2)),"fit_ambiguous_or_residual")
    ag=[a[2] for a in axes];gg=[a[0] for a in axes]
    need(max(ag)/min(ag)<=1.35 and all(abs(g/statistics.median(gg)-1)<=.20 for g in gg),"scale_inconsistent")
    def vectors(s):
        gyro=tuple(signs[j]*(s["raw"][p[j]]-axes[j][1])/axes[j][0] for j in range(3))
        acc=tuple(signs[j]*(s["raw"][3+p[j]]-axes[j][3])/axes[j][2] for j in range(3))
        return gyro,acc
    # Preserve earlier physical still limits, with independent gravity reference.
    for i in HOLD:
        z=[(s,r) for s,r in pairs[i] if s["r"]>=pairs[i][-1][0]["r"]-1300]
        v=[vectors(s) for s,r in z];gm=tuple(mean([g[j] for g,a in v]) for j in range(3));am=tuple(mean([a[j] for g,a in v]) for j in range(3))
        need(norm(gm)<=100/14 and .78<=norm(am)<=1.22,f"physical_static_bias_or_gravity_{i}")
        need(all(norm(tuple(g[j]-gm[j] for j in range(3)))<=120/14 and norm(tuple(a[j]-am[j] for j in range(3)))<=.10*norm(am) for g,a in v),f"physical_static_spread_{i}")
    # Integrate physical Z rate over genuine host-response intervals, report
    # only a candidate because cache timing is not independently verified.
    all_roll=nearest([s for s in motion if s["p"]<15],refs)
    angle=0;worst=0;previous=None;end_errors={}
    for s,r in all_roll:
        g,a=vectors(s)
        need(norm(tuple(a[j]-r[7+j] for j in range(3)))<=.38,"gravity_reference_residual")
        need(norm(tuple(g[j]-r[4+j] for j in range(3)))<=max(12,.20*norm(r[4:7])),"gyro_holdout_residual")
        if previous:
            old,og=previous;dt=(s["r"]-old["r"])/1000
            need(0<dt<=.05500001,"integration_gap")
            angle+=(g[2]+og)*.5*dt
        previous=(s,g[2]);e=abs(angle-r[1]);worst=max(worst,e)
        if s["p"] in (2,4,6,8,10,12,14):end_errors[s["p"]]=round(e,3)
    need(worst<=18 and all(v<=10 for v in end_errors.values()),"unwrapped_reference_agreement")
    return {"signed_axes":[signs[j]*(p[j]+1) for j in range(3)],"gyro_count_per_dps_candidate":gg,"acc_count_per_g_candidate":ag,"max_roll_error_deg_candidate":round(worst,3),"endpoint_errors_deg_candidate":end_errors}
def analyze(report,ref=None,proof=None):
    result={"hardware_qualified":False,"device_clock":"absent","device_sequence":"absent","native_driving":"blocked","physical_trace_candidate":False,"trace_complete":False}
    try:
        rows,phases,count,origin=parse(report);active,motion,stats=structure(rows,phases,count)
        result.update(stats);result["trace_complete"]=True;result["host_origin_qpc_ms"]=origin
        if ref is None:raise EvidenceError("independent_reference_missing")
        refs=load_ref(ref,proof or {},origin);result.update(fit_and_holdout(active,motion,refs));result["physical_trace_candidate"]=True
        result["reason"]="device_sample_clock_and_sequence_absent_even_with_good_candidate"
    except (EvidenceError,ValueError,KeyError,TypeError,IndexError,OverflowError) as e:
        result["reason"]=str(e)
    return result
def main():
    p=argparse.ArgumentParser();p.add_argument("report");p.add_argument("--reference");p.add_argument("--proof");a=p.parse_args()
    report=pathlib.Path(a.report).read_bytes();encoding="utf-16" if report.startswith((b"\xff\xfe",b"\xfe\xff")) else "utf-8-sig"
    result=analyze(report.decode(encoding),pathlib.Path(a.reference).read_text() if a.reference else None,json.loads(pathlib.Path(a.proof).read_text()) if a.proof else None)
    print(json.dumps(result,ensure_ascii=False,indent=2));return 0 if result["trace_complete"] else 2
if __name__=="__main__":raise SystemExit(main())

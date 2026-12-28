import importlib.util, pathlib, csv, io, math
spec=importlib.util.spec_from_file_location("validate",pathlib.Path(__file__).with_name("kp40-reference-validate.py"));m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
def fixture():
    rows=[];phases=[];last_request=-33
    def emit(phase,t,angle,vel,gravity):
        nonlocal last_request
        raw=tuple(round(v*10)+b for v,b in zip(vel,(5,-7,11)))+tuple(round(v*4096)+b for v,b in zip(gravity,(21,-13,8)))
        raw=(raw[0]+len(rows)%3-1,)+raw[1:]
        duplicate=int(bool(rows) and raw==rows[-1][1])
        line=["KP40REF_ROW",str(len(rows)+1),str(phase),"1",str(t),str(t+1),str(t+18),*map(str,raw),str(duplicate),"",""]
        rows.append((",".join(line),raw));last_request=t
    for phase,n,period,_ in m.RAMP:
        for k in range(n):
            t=0 if not rows else last_request+max(period,33)
            emit(phase,t,(0,0,0),(0,0,0),(0,0,1))
    starts=[];prev=last_request+18+1000 # acknowledged transition after flat confirmation/fixture preparation
    pose=(0.,0.,0.)
    for i,d in enumerate(m.DUR):
        finish=m.ENDPOINTS[i] if i in m.HOLD else m.ENDPOINTS[i+1]
        starts.append((prev,prev+d,pose,finish))
        phases.append(f"KP40REF_PHASE,{i},{prev},{prev+d},{prev+d},PASS")
        prev+=d+1;pose=finish
    def reference(t):
        chosen=next((s for s in starts if t<s[1]),starts[-1]);a,b,old,new=chosen
        delta=(max(0,min(b,t)-a))/1000;duration=(b-a)/1000;ramp=.15
        rate_time=min(delta,duration-delta,ramp)/ramp
        integral= delta*delta/(2*ramp) if delta<=ramp else delta-ramp/2 if delta<=duration-ramp else duration-ramp-(duration-delta)**2/(2*ramp)
        angle=tuple(old[j]+(new[j]-old[j])*integral/(duration-ramp) for j in range(3))
        vel_euler=tuple((new[j]-old[j])*rate_time/(duration-ramp) for j in range(3))
        # Euler ordering is valid for this fixture: each motion pivots a single
        # orthogonal axis and returns to center before changing axes.
        roll,pitch,yaw=map(math.radians,angle)
        accel=(math.sin(roll)*math.cos(pitch),math.cos(roll)*math.cos(pitch),-math.sin(pitch))
        v=(vel_euler[1],vel_euler[2],vel_euler[0])
        return angle,v,accel
    # Same host cadence globally through all motion phase transitions.
    t=starts[0][0]-18
    for i,(a,b,_,_) in enumerate(starts):
        while t+18<=b:
            angle,v,g=reference(t+18);emit(i,t,angle,v,g);t+=33
    report="\n".join([f"KP40REF_BEGIN,1,{len(rows)},{len(rows)},{len(rows)},1","KP40REF_CLOCK,host_relative_ms,host_origin_qpc_ms=100000.123456,device_sample_sequence=absent,device_sample_timestamp=absent",*phases,*(z[0] for z in rows),f"KP40REF_END,{len(rows)},{len(phases)}"])
    f=io.StringIO();w=csv.writer(f,lineterminator="\n");w.writerow(m.REF_FIELDS)
    for t in range(starts[0][0]-30,starts[-1][1]+30,10):
        angle,v,g=reference(t);w.writerow((t,*angle,*v,*g))
    proof=dict(independent_mechanical_reference=True,clock_aligned_to_report_origin=True,reference_description="SYNTHETIC independent physical generator",alignment_uncertainty_ms=0,host_origin_qpc_ms=100000.123456)
    return report,f.getvalue(),proof
r,ref,proof=fixture()
a=m.analyze(r,ref,proof)
assert a["trace_complete"] and a["physical_trace_candidate"] and not a["hardware_qualified"],a
assert m.analyze(r)["reason"]=="independent_reference_missing"
assert not m.analyze(r,ref,{**proof,"host_origin_qpc_ms":0})["physical_trace_candidate"]
assert not m.analyze(r.replace("device_sample_sequence=absent","device_sample_sequence=7"))["trace_complete"]
assert not m.analyze(r.replace(r.splitlines()[0],r.splitlines()[0].rsplit(",",1)[0]+",0"))["trace_complete"]
assert not m.analyze(r.replace(",PASS\n",",static_gyro_span\n",1))["trace_complete"]
line=next(x for x in r.splitlines() if x.startswith("KP40REF_ROW,100,"))
assert not m.analyze(r.replace(line+"\n",""))["trace_complete"]
lines=r.splitlines();first=next(i for i,x in enumerate(lines) if x.startswith("KP40REF_ROW,") and x.split(",")[2]=="0")
for j in range(first+1,first+12):
    x=lines[j].split(",");x[7:13]=lines[first].split(",")[7:13];x[13]="1";lines[j]=",".join(x)
def recompute_dup(ls):
    prev=None
    for i,line in enumerate(ls):
        if line.startswith("KP40REF_ROW,"):
            x=line.split(",");raw=x[7:13];x[13]=str(int(raw==prev));prev=raw;ls[i]=",".join(x)
    return "\n".join(ls)
frozen=m.analyze(recompute_dup(lines))
assert not frozen["trace_complete"] and frozen["reason"]=="frozen_or_indistinguishable_cache",frozen
lines=r.splitlines();i=next(i for i,x in enumerate(lines) if x.startswith("KP40REF_ROW,") and x.split(",")[2]=="0")+30
x=lines[i].split(",");x[7]=str(int(x[7])+500);lines[i]=",".join(x)
unstable=m.analyze(recompute_dup(lines))
assert not unstable["trace_complete"] and "static_gyro_span" in unstable["reason"],unstable
ref_rows=list(csv.reader(io.StringIO(ref)))
for row in ref_rows[1:]:
    if float(row[1])>400:row[1]="90"
bad_ref="\n".join(",".join(row) for row in ref_rows)
bad=m.analyze(r,bad_ref,proof)
assert bad["trace_complete"] and not bad["physical_trace_candidate"] and not bad["hardware_qualified"],bad
print("PASS: complete known synthetic 900-degree/reference trace, absent device time hard-block, incomplete/unstable/frozen/false metadata rejected; no hardware claim.")

"""Replay a previously obtained public SDL issue #16700 capture (never downloads).
Usage: python replay.py PATH-TO-CAPTURE.zip
Outputs aggregates only: do not print identity bytes, serials, or individual frames.
The replay independently checks source-level raw layout, not SDL runtime or vJoy.
"""
import collections
import hashlib
import io
import math
from pathlib import Path
import struct
import sys
import zipfile

WIRELESS = "9934a0aa211ad27895634c3d6a424ecb777761a66ee250a9f8e805153a44fc0f"
WIRED = "f258a78b80269d175d64f27c6a483bc780909d8fcbc363ca48f65c7f6bd09a79"

def require(condition, message):
    if not condition:
        raise ValueError(message)

def f32(x):
    return struct.unpack("<f", struct.pack("<f", x))[0]

def trigger(byte):
    signed = byte*257 - 32768
    half = int(f32(f32((signed+32768)/65535)*32767))
    return (half*255+16383)//32767

def pair(report, lo, hi):
    return struct.unpack("<h", bytes((report[lo], report[hi])))[0]

def parse(report):
    if len(report)!=32 or report[:2]!=b"\x04\xfe":
        return None
    g = [pair(report,26,27),pair(report,18,20),pair(report,29,30)]
    a = [-pair(report,11,12),pair(report,15,16),-pair(report,13,14)]
    return g,a,trigger(report[23]),trigger(report[24])

def main(path):
    data=Path(path).read_bytes()
    digest=hashlib.sha256(data).hexdigest()
    require(digest in (WIRELESS,WIRED),"capture SHA256 not approved")
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        capture=z.read(next(n for n in z.namelist() if n.endswith(".pcapng")))
    p=0
    identities=collections.Counter()
    frames=[]
    while p+12<=len(capture):
        kind,length=struct.unpack_from("<II",capture,p)
        require(length>=12 and length%4==0 and p+length<=len(capture) and
                struct.unpack_from("<I",capture,p+length-4)[0]==length,
                "invalid capture block")
        block=capture[p+8:p+length-4];p+=length
        if kind!=6:continue
        _,high,low,captured,_=struct.unpack_from("<IIIII",block)
        raw=block[20:20+captured]
        require(len(raw)==captured,"truncated capture packet")
        if len(raw)<27:continue
        header,_,_,_,_,_,_,ep,transfer,size=struct.unpack_from("<HQIHBHHBBI",raw)
        report=raw[header:header+size]
        # The verified vendor MI_02 input endpoint from exact fixture descriptors.
        if transfer!=1 or ep!=0x83 or len(report)!=32:continue
        if report[:2]==b"\x04\xff" and report[15]==0xEC:
            identities[(report[3],report[9]|report[10]<<8,report[13])]+=1
        if report[:2]==b"\x04\xfe":
            frames.append(((high<<32)|low, report))
    require(p==len(capture),"trailing malformed capture")
    wireless=digest==WIRELESS
    expected_count=50854 if wireless else 40538
    require(identities=={(95,0x5315,0 if wireless else 1):5 if wireless else 2},
            "identity/firmware/transport mismatch")
    require(len(frames)==expected_count,"frame count mismatch")
    require(all(trigger(v)==v for v in range(256)),"trigger conversion mismatch")
    samples=[]
    check_count=0
    for _,report in frames:
        result=parse(report)
        require(result is not None and result[2:]==(report[23],report[24]),
                "raw trigger offsets mismatch")
        for damaged in (report[:31],b"\x04\xff"+report[2:],
                        b"\x05\xfe"+report[2:],report+b"\0"):
            require(parse(damaged) is None,"bad frame accepted")
        check_count+=5
        samples.append(result)
    l=set(s[2] for s in samples);r=set(s[3] for s in samples)
    lm=sum(0<s[2]<255 and s[3]==0 for s in samples)
    rm=sum(0<s[3]<255 and s[2]==0 for s in samples)
    simultaneous=sum(s[2]>0 and s[3]>0 for s in samples)
    zeros=sum(not any(s[0]+s[1]) for s in samples)
    require((len(l),len(r),lm,rm,simultaneous,zeros)==
        ((110,113,325,410,0,0) if wireless else (162,162,805,743,0,0)),
        "recorded trigger/motion evidence differs")
    print("capture SHA256",digest)
    print("raw frames",len(samples),"; identity",dict(identities),
          "; malformed/trigger checks",check_count)
    print("independent real LT/RT distinct values",len(l),len(r),
          "; mid/other zero",lm,rm,"; simultaneous",simultaneous,"; six-axis zero",zeros)
    if wireless:
        times=[t for t,_ in frames]
        intervals=sorted(b-a for a,b in zip(times,times[1:]))
        require(intervals[0]>0 and intervals[-1]==4008,"capture timestamp integrity")
        percentile=lambda q: intervals[int((len(intervals)-1)*q)]/1000
        thresholds=[]
        for g,a,_,_ in samples:
            norm_g=math.sqrt(sum((x*y/32767*16)**2
                                for x,y in zip(g,(-132000,-130000,-2000))))
            norm_a=math.sqrt(sum((x*8)**2 for x in a))
            thresholds.append(norm_g<=64000 and 512<=norm_a<=6144)
        require(all(thresholds),"nominal source threshold mismatch")
        print("host interval p50/p95/p99/max ms",*[percentile(q) for q in (.5,.95,.99,1)])
        print("existing nominal magnitude gate",sum(thresholds),"/",len(samples))
    print("PASS actual published capture offline replay; no hardware, no physical normalization, no driving.")

if __name__=="__main__":
    if len(sys.argv)!=2:
        raise SystemExit("Supply the local previously obtained ZIP; no downloader is included.")
    main(sys.argv[1])

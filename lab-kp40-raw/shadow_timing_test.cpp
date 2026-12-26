#include "stream.h"
#include <iostream>
using namespace kp40_v5;
Block fixture(std::vector<double> gaps){Block b;double t=100;b.Add({t,19});for(auto d:gaps){t+=d;b.Add({t,19});}b.windowStart=b.s.front().ms;b.windowEnd=t;return b;}
int main(){
 std::vector<double>a(26,49);a.insert(a.end(),23,28);auto A=fixture(a);
 auto B=fixture(std::vector<double>(49,40.47));std::vector<double>c(24,36.809208333333);c.insert(c.end(),21,42.986);c.insert(c.end(),3,48.981);c.push_back(49.993);auto C=fixture(c);
 if(!RampPassed(A,Ramps.back())||A.MinWindowCount(1250)!=25||RampPassed(B,Ramps.back())||B.MinWindowCount(1250)!=30||B.TailIntervals(450)!=10)return 1;
 if(RampPassed(C,Ramps.back())||std::abs(C.Coverage()-1983.063)>.001||std::abs(C.Percentile(.5)-42.986)>.001||std::abs(C.Percentile(.95)-48.981)>.001)return 2;
 std::cout<<"Synthetic shadow/gate counterexamples passed; no real per-frame data inferred.\n";
}

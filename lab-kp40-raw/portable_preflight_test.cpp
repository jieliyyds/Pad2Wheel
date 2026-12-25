#include <iostream>
#include "preflight_selftest.h"
int main(){
    unsigned rc=kp40_preflight::RunPreflightSelftest();
    if(rc){std::cerr<<"FAIL preflight case "<<rc<<"\n";return static_cast<int>(rc);}
    std::cout<<"PASS 38 cases: same-report ambiguity, stable recovery, persistent oscillation, cross-window drift, limits and detailed failures\n";
    return 0;
}

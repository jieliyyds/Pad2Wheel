#include <iostream>
#include "stream_selftest.h"
int main(){unsigned total=0;auto error=kp40_v5::RunStreamSelftest(&total);if(error){std::cerr<<"V5 shared selftest failed case "<<error<<"\n";return 1;}std::cout<<total<<" V5 shared state/stream, 24 right-handed maps, mirrored rejection and pedal regression PASS\n";return 0;}

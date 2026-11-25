#include "../Native/equalizer_dsp.h"
#include <cstdio>
#include <cstdlib>

static void require(bool valid,const char* message) {
    if(!valid){std::fprintf(stderr,"%s\n",message);std::exit(1);}
}
static double sine(int sample,double frequency) {
    return std::sin(6.283185307179586*frequency*sample/48000);
}
int main() {
    using winpod::Equalizer;
    Equalizer flat;
    for(int i=0;i<12000;++i) {
        auto out=flat.process(0.25*sine(i,997),-0.17*sine(i,8000));
        double ref=i>=192?0.25*sine(i-192,997):0;
        require(std::abs(out.left-ref)<1e-12,"Flat EQ altered signal");
    }
    for(int group=0;group<2;++group) {
        Equalizer eq;
        std::array<double,11> gains{};
        const int first=group?8:4,last=group?10:7;
        double peak=0,error=0;
        for(int i=0;i<96000;++i) {
            if(i%643==0){
                for(int k=first;k<=last;++k)gains[k]=(i/643)%3==0?-12:12;
                eq.set(gains);
            }
            double in=.67*sine(i,group?8000:997)+.25*sine(i,group?4200:350);
            auto out=eq.process(in,-.5*in);
            require(std::isfinite(out.left),"Unstable filter");
            peak=std::max(peak,std::abs(out.left));
            error=std::max(error,std::abs(out.right+.5*out.left));
        }
        std::printf("%s dense automation peak %.6f, stereo error %.3g\n",group?"treble":"vocal",peak,error);
        require(peak<=.96600001 && peak>.9 && error<1e-10,"Peak protection or stereo balance failed");
    }
    Equalizer cut;
    std::array<double,11> curve{};curve[6]=-10;cut.set(curve);
    double input=0,output=0;
    for(int i=0;i<48000;++i){
        double out=cut.process(.1*sine(i,1000),0).left;
        if(i>=24000){double ref=.1*sine(i-192,1000);input+=ref*ref;output+=out*out;}
    }
    double attenuation=10*std::log10(output/input);
    std::printf("1 kHz response %.3f dB, flat path delay 192 frames (4 ms)\n",attenuation);
    require(std::abs(attenuation+10)<.01,"Incorrect frequency response");
    Equalizer changing,reference;
    curve={};curve[8]=12;
    for(int i=0;i<=10000+192;++i){
        if(i==10000) changing.set(curve);
        double v=.2*sine(i,4000);
        double delta=changing.process(v,0).left-reference.process(v,0).left;
        require(std::abs(delta)<.001,"Abrupt gain change on first updated frame");
    }
}


#pragma once
#include <algorithm>
#include <array>
#include <cmath>

namespace winpod {
struct Stereo { double left=0, right=0; };

// The next block is known before the preceding one is rendered. Shared gain
// protects stereo peaks without changing their balance or clipping the waveform.
class PeakLimiter {
    static constexpr int block=96;
    std::array<Stereo,block> incoming{}, staged{}, output{};
    int position=0;
    double peak=0, stagedSafe=1, boundary=1;
public:
    Stereo process(Stereo frame) {
        Stereo result=output[position];
        incoming[position++]=frame;
        peak=std::max({peak,std::abs(frame.left),std::abs(frame.right)});
        if(position==block) {
            double nextSafe=peak>0.966 ? 0.966/peak : 1;
            double end=std::min({stagedSafe,nextSafe,boundary+(1-boundary)*0.02469});
            for(int i=0;i<block;++i) {
                double gain=boundary+(end-boundary)*(i+1)/block;
                output[i]={staged[i].left*gain,staged[i].right*gain};
            }
            staged.swap(incoming);
            stagedSafe=nextSafe; boundary=end; peak=0; position=0;
        }
        return result;
    }
};

class Equalizer {
    static constexpr int ramp=960;
    struct Peak { double k=0,a1=0,a2=0; };
    struct History { double x1=0,x2=0,y1=0,y2=0; };
    struct Band {
        Peak current{},target{},step{};
        History history[2]{};
        bool active=false;
        void tune(double hz,double db) {
            const double w=6.283185307179586*hz/48000, a=std::pow(10.,db/40);
            const double alpha=std::sin(w)/(2*1.41421356237), d=1+alpha/a;
            target={alpha*(a-1/a)/d,-2*std::cos(w)/d,(1-alpha/a)/d};
            if(!active) { current.a1=target.a1; current.a2=target.a2; }
            active=active || db!=0;
            step={(target.k-current.k)/ramp,(target.a1-current.a1)/ramp,(target.a2-current.a2)/ramp};
        }
        void advance(bool last) {
            if(last) current=target;
            else {current.k+=step.k;current.a1+=step.a1;current.a2+=step.a2;}
        }
        double process(double x,int ch) {
            auto& h=history[ch];
            // The RBJ peaking section is dry signal plus a band-pass residual.
            double y=active ? current.k*(x-h.x2)-current.a1*h.y1-current.a2*h.y2 : 0;
            if(current.k==0 && std::abs(y)<1e-15 && std::abs(h.y1)<1e-15)y=0;
            h.x2=h.x1;h.x1=x;h.y2=h.y1;h.y1=y;
            return x+y;
        }
    };
    std::array<Band,10> bands{};
    std::array<double,11> last{};
    double pre=1,targetPre=1,preStep=0;
    int remaining=0;
    PeakLimiter limiter;
public:
    void set(const std::array<double,11>& gains) {
        if(last==gains)return;
        static constexpr double frequency[]={32,64,125,250,500,1000,2000,4000,8000,16000};
        targetPre=std::pow(10.,gains[0]/20);
        preStep=(targetPre-pre)/ramp;
        for(int i=0;i<10;++i)bands[i].tune(frequency[i],gains[i+1]);
        last=gains;remaining=ramp;
    }
    Stereo process(double left,double right) {
        if(remaining>0) {
            bool done=--remaining==0;
            pre=done?targetPre:pre+preStep;
            for(auto& band:bands)band.advance(done);
        }
        left*=pre;right*=pre;
        for(auto& band:bands) {left=band.process(left,0);right=band.process(right,1);}
        return limiter.process({left,right});
    }
};
}


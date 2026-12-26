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
    using airtoss::Equalizer;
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
        require(peak<=.98850001 && peak>.9 && error<1e-10,"Peak protection or stereo balance failed");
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

    {
        airtoss::DriftBuffer buf;
        std::array<float, 960> out{};
        for (int i = 0; i < 960; ++i) {
            double v = 0.5 * sine(i, 1000);
            buf.push({v, -v});
        }
        int produced = 960;
        double maxErr = 0.0;
        for (int step = 0; step < 100; ++step) {
            buf.pull(out.data(), 480);
            int base = produced - 960;
            for (int k = 0; k < 480; ++k) {
                double expected = 0.5 * sine(base + k, 1000);
                maxErr = std::max(maxErr, std::abs(out[2 * k] - expected));
            }
            for (int k = 0; k < 480; ++k) {
                double v = 0.5 * sine(produced++, 1000);
                buf.push({v, -v});
            }
        }
        require(buf.overflow_drops() == 0 && buf.emergency_trims() == 0 && buf.underruns() == 0,
            "Nominal DriftBuffer dropped or underran");
        require(maxErr < 0.02, "Nominal DriftBuffer waveform error too large");
        std::printf("DriftBuffer nominal 1:1 maxErr %.5f, fill %u\n", maxErr, buf.size());
    }

    for (int sign : {1, -1}) {
        airtoss::DriftBuffer buf;
        std::array<float, 960> out{};
        double rate = 1.0 + sign * 0.0001; // +/-100 ppm clock drift over 5 simulated minutes
        for (int i = 0; i < 960; ++i) {
            double v = 0.4 * sine(i, 440);
            buf.push({v, v});
        }
        double acc = 0.0;
        long long idx = 960;
        unsigned prePullFill = 0;
        for (int step = 0; step < 30000; ++step) {
            acc += 480.0 * rate;
            int nPush = static_cast<int>(acc);
            acc -= nPush;
            for (int k = 0; k < nPush; ++k) {
                double v = 0.4 * sine(static_cast<int>(idx % 48000), 440);
                buf.push({v, v});
                ++idx;
            }
            prePullFill = buf.size();
            buf.pull(out.data(), 480);
        }
        std::printf("DriftBuffer %+d ppm after 5 min: pre-pull %u, post-pull %u, ratio %.6f\n",
            sign * 100, prePullFill, buf.size(), buf.last_ratio());
        require(buf.overflow_drops() == 0 && buf.emergency_trims() == 0 && buf.underruns() == 0,
            "Clock drift simulation suffered drops or underruns");
        require(prePullFill >= 760 && prePullFill <= 1160 && buf.size() >= 280,
            "Clock drift buffer failed to stabilize near target");
    }

    {
        airtoss::DriftBuffer buf;
        std::array<float, 960> out{};
        for (int i = 0; i < 3000; ++i) {
            buf.push({0.25, 0.25});
        }
        buf.pull(out.data(), 480);
        require(buf.emergency_trims() == 1, "Expected one smooth emergency trim");
        require(buf.size() >= 470 && buf.size() <= 490, "Unexpected fill after emergency trim");
        std::printf("DriftBuffer burst trim ok: fill %u, trims %llu\n", buf.size(), buf.emergency_trims());
    }
}


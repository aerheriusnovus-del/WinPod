#pragma once
#include <algorithm>
#include <array>
#include <cmath>

namespace airtoss {
struct Stereo { double left=0, right=0; };

// Two-block lookahead limiter (2 * 96 = 192 frames, ~4.0 ms at 48 kHz).
// Shared gain protects stereo peaks without changing their balance or clipping the waveform.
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
            double nextSafe=peak>0.9885 ? 0.9885/peak : 1;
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

// Bridges capture and render endpoints that run on slightly different audio clocks.
// Uses 4-point Catmull-Rom cubic Hermite interpolation near the target fill and crossfades on rare large trims.
class DriftBuffer {
    static constexpr unsigned capacity = 4096;
    static constexpr unsigned target = 960;
    static constexpr unsigned trim_threshold = 2880;
    static constexpr unsigned fade_frames = 64;
    static constexpr unsigned prime_threshold = 960;
    std::array<Stereo, capacity> ring{};
    unsigned head = 0;
    unsigned count = 0;
    double read_pos = 0.0;
    bool primed_ = false;
    bool in_underrun = false;
    Stereo prev_in{};
    Stereo last_out{};
    unsigned fade_in = 32;
    unsigned long long overflow_drops_ = 0;
    unsigned long long emergency_trims_ = 0;
    unsigned long long underruns_ = 0;
    double last_ratio_ = 1.0;

    static double hermite(double y0, double y1, double y2, double y3, double t) {
        double c0 = y1;
        double c1 = 0.5 * (y2 - y0);
        double c2 = y0 - 2.5 * y1 + 2.0 * y2 - 0.5 * y3;
        double c3 = 0.5 * (y3 - y0) + 1.5 * (y1 - y2);
        return ((c3 * t + c2) * t + c1) * t + c0;
    }

    const Stereo& at(unsigned offset) const {
        unsigned tail = (head + capacity - count) % capacity;
        return ring[(tail + offset) % capacity];
    }
    void set_at(unsigned offset, Stereo value) {
        unsigned tail = (head + capacity - count) % capacity;
        ring[(tail + offset) % capacity] = value;
    }
    void pop_front(unsigned n) {
        n = std::min(n, count);
        if (n > 0) {
            prev_in = at(n - 1);
            count -= n;
        }
    }
    void trim_excess() {
        if (count <= trim_threshold) return;
        unsigned drop = count - target;
        if (drop > 0 && count >= drop + fade_frames) {
            for (unsigned i = 0; i < fade_frames; ++i) {
                double t = static_cast<double>(i + 1) / static_cast<double>(fade_frames + 1);
                Stereo a = at(i);
                Stereo b = at(drop + i);
                set_at(drop + i, { a.left * (1.0 - t) + b.left * t, a.right * (1.0 - t) + b.right * t });
            }
        }
        pop_front(drop);
        prev_in = count > 0 ? at(0) : Stereo{};
        read_pos = 0.0;
        ++emergency_trims_;
    }

public:
    void push(Stereo frame) {
        if (count >= capacity) {
            pop_front(1);
            read_pos = 0.0;
            ++overflow_drops_;
        }
        ring[head] = frame;
        head = (head + 1) % capacity;
        ++count;
        if (count >= prime_threshold) {
            primed_ = true;
        }
    }

    void pull(float* dst, unsigned frames) {
        if (!dst || frames == 0) return;
        if (!primed_) {
            std::fill_n(dst, static_cast<size_t>(frames) * 2, 0.0f);
            return;
        }
        trim_excess();
        double buffered = static_cast<double>(count) - read_pos;
        double err = buffered - static_cast<double>(target);
        double ratio = std::clamp(1.0 + err / 24000.0, 0.9985, 1.0015);
        last_ratio_ = ratio;

        for (unsigned i = 0; i < frames; ++i) {
            if (count == 0) {
                if (!in_underrun) {
                    in_underrun = true;
                    ++underruns_;
                }
                fade_in = 0;
                last_out.left *= 0.85;
                last_out.right *= 0.85;
                dst[2 * i] = static_cast<float>(last_out.left);
                dst[2 * i + 1] = static_cast<float>(last_out.right);
                continue;
            }
            in_underrun = false;
            Stereo y0 = prev_in;
            Stereo y1 = at(0);
            Stereo y2 = count >= 2 ? at(1) : y1;
            Stereo y3 = count >= 3 ? at(2) : y2;
            Stereo s{
                hermite(y0.left, y1.left, y2.left, y3.left, read_pos),
                hermite(y0.right, y1.right, y2.right, y3.right, read_pos)
            };
            if (fade_in < 32) {
                ++fade_in;
                double alpha = static_cast<double>(fade_in) / 32.0;
                s.left = last_out.left + (s.left - last_out.left) * alpha;
                s.right = last_out.right + (s.right - last_out.right) * alpha;
            }
            last_out = s;
            dst[2 * i] = static_cast<float>(s.left);
            dst[2 * i + 1] = static_cast<float>(s.right);

            read_pos += ratio;
            unsigned advance = static_cast<unsigned>(read_pos);
            if (advance > 0) {
                pop_front(advance);
                read_pos = count == 0 ? 0.0 : read_pos - static_cast<double>(advance);
            }
        }
    }

    bool primed() const { return primed_; }
    unsigned size() const { return count; }
    unsigned long long overflow_drops() const { return overflow_drops_; }
    unsigned long long emergency_trims() const { return emergency_trims_; }
    unsigned long long underruns() const { return underruns_; }
    double last_ratio() const { return last_ratio_; }
};
}


// Deterministic v783 CPU backend. The Python owner pins the validated CSR buffers.
#include <algorithm>
#include <array>
#include <climits>
#include <cstdint>
#include <vector>

namespace {
constexpr double Rest = -0.052000000000000005;
constexpr int Delay = 18;
struct Cell {
    double v, g;
    int until, index;
};
struct Spike { int index, tick; };
static_assert(sizeof(Spike) == 8 && sizeof(int) == sizeof(std::int32_t));
struct Network {
    const int *row, *target;
    const double *weight;
    const int *inputs;
    const int channels;
    int tick = 0;
    std::vector<int> location, lockout;
    std::vector<Cell> touched;
    std::array<std::vector<int>, Delay + 1> history;
    std::vector<Spike> output;

    Network(int n, const int *r, const int *to, const double *w, int count, const int *ids)
        : row(r), target(to), weight(w), inputs(ids), channels(count), location(n, -1), lockout(n, 22) {
        touched.reserve(n);
        for (int i = 0; i < channels; ++i) lockout[inputs[i]] = 1;
    }

    void reset() {
        tick = 0;
        for (auto &slot : history) slot.clear();
        output.clear();
        touched.clear();
        std::fill(location.begin(), location.end(), -1);
    }

    // Rest is a fixed point until the first impulse. Never drop a cell after activation.
    Cell& activate(int id) {
        auto& p = location[id];
        if (p < 0) {
            p = static_cast<int>(touched.size());
            touched.push_back({Rest, 0., 0, id});
        }
        return touched[p];
    }

    void advance(const unsigned char *drive) {
        auto& fired = history[tick % history.size()];
        fired.clear();
        for (auto& x : touched) {
            if (x.until > tick) continue;
            // Exact linear LIF update at dt=0.1 ms, in Brian2 NumPy evaluation order.
            x.v = -0.00025935108198051754 + (0.004937935295309026*x.g + 0.9950124791926823*x.v);
            x.g *= 0.9801986733067553;
            if (x.v > -0.045) {
                fired.push_back(x.index);
                x.v = Rest;
                x.g = 0.;
                x.until = tick + lockout[x.index];
            }
        }
        std::sort(fired.begin(), fired.end());
        for (int id : fired) output.push_back({id, tick});
        // Incoming events are suppressed on the reset tick, including stimulated cells.
        for (int id : history[(tick + 1) % history.size()]) {
            for (int edge = row[id]; edge < row[id+1]; ++edge) {
                auto& cell = activate(target[edge]);
                if (cell.until <= tick) cell.g += weight[edge];
            }
        }
        for (int i = 0; i < channels; ++i) {
            if (!drive[i]) continue;
            auto& cell = activate(inputs[i]);
            if (cell.until <= tick) cell.v += 0.06875;
        }
        ++tick;
    }
};
}

#define API extern "C" __declspec(dllexport)
API Network* create_network(int n, int edges, const int *row, const int *dst, const double *w,
                            int count, const int *ids) noexcept {
    if (n <= 0 || edges < 0 || count < 1 || count > n || !row || !ids || !dst || !w ||
        row[0] || row[n] != edges) return nullptr;
    for (int i = 0; i < n; ++i) if (row[i] > row[i+1]) return nullptr;
    for (int i = 0; i < count; ++i) if (ids[i] < 0 || ids[i] >= n) return nullptr;
    for (int j = 0; j < edges; ++j) if (dst[j] < 0 || dst[j] >= n) return nullptr;
    try { return new Network(n, row, dst, w, count, ids); }
    catch (...) { return nullptr; }
}
API void destroy_network(Network *p) noexcept { delete p; }
API void reset_network(Network *p) noexcept { p->reset(); }

// Output is borrowed until the next call. Errors invalidate the session. No capacity truncation.
API int advance_network(Network *p, int start, int length, const unsigned char *events,
                         const Spike **result, int *active) noexcept {
    if (!p || !events || !result || !active || start != p->tick ||
        length < 1 || length > 10000 || start > INT_MAX - length - 22) return -1;
    try {
        p->output.clear();
        for (int i = 0; i < length; ++i, events += p->channels) p->advance(events);
        if (p->output.size() > INT_MAX) return -2;
        *result = p->output.data();
        *active = static_cast<int>(p->touched.size());
        return static_cast<int>(p->output.size());
    } catch (...) { return -2; }
}

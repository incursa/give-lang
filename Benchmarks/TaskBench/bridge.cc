// Local adapter only. The graph and point execution come from Task Bench core.
#include "core.h"
#include <cassert>
#include <map>
#include <utility>
#include <vector>

using Coord = std::pair<long, long>;
struct Point {
    Coord pos;
    Coord output{-1, -1};
    std::vector<int> inputs;
    std::vector<const char*> buffers;
    std::vector<size_t> sizes;
};

struct Graph {
    TaskGraph graph;
    std::vector<Point> points;

    explicit Graph(TaskGraph g) : graph(g) {
        assert(sizeof(Coord) == g.output_bytes_per_task && g.scratch_bytes_per_task == 0);
        std::map<Coord, int> ids;
        for (long t = 0; t < g.timesteps; ++t) {
            long start = g.offset_at_timestep(t);
            for (long x = start; x < start + g.width_at_timestep(t); ++x) {
                Point point;
                point.pos = {t, x};
                for (auto span : g.dependencies(g.dependence_set_at_timestep(t), x)) {
                    for (long p = span.first; p <= span.second; ++p) {
                        auto found = ids.find({t - 1, p});
                        if (found != ids.end()) point.inputs.push_back(found->second);
                    }
                }
                ids.emplace(point.pos, points.size() + 1);
                points.push_back(std::move(point));
            }
        }
        // The vector is now stable. Buffer order is part of execute_point's ABI.
        for (auto& p : points) {
            for (int id : p.inputs) {
                p.buffers.push_back(reinterpret_cast<const char*>(&points[id - 1].output));
                p.sizes.push_back(sizeof(Coord));
            }
        }
    }

    void run(Point& p) const {
        graph.execute_point(p.pos.first, p.pos.second,
            reinterpret_cast<char*>(&p.output), sizeof(Coord),
            p.buffers.data(), p.sizes.data(), p.inputs.size(), nullptr, 0);
    }
};

extern "C" {
Graph* tb_create(const char* type, int width, int steps, int iterations, int* count) {
    std::vector<std::string> args{"bench", "-type", type, "-width", std::to_string(width),
        "-steps", std::to_string(steps), "-kernel", iterations ? "compute_bound" : "empty",
        "-iter", std::to_string(iterations)};
    std::vector<char*> argv;
    for (auto& arg : args) argv.push_back(&arg[0]);
    App app(static_cast<int>(argv.size()), argv.data());
    auto g = new Graph(app.graphs.at(0));
    *count = static_cast<int>(g->points.size());
    return g;
}

void tb_destroy(Graph* g) { delete g; }

int tb_describe(Graph* g, int id, int* t, int* x, int* inputs, int capacity) {
    const auto& p = g->points.at(id - 1);
    *t = static_cast<int>(p.pos.first);
    *x = static_cast<int>(p.pos.second);
    assert(p.inputs.size() <= static_cast<size_t>(capacity));
    for (size_t i = 0; i < p.inputs.size(); ++i) inputs[i] = p.inputs[i];
    return static_cast<int>(p.inputs.size());
}

void tb_point(Graph* g, int id) { g->run(g->points.at(id - 1)); }
void tb_serial(Graph* g) { for (auto& p : g->points) g->run(p); }
void tb_reset(Graph* g) { for (auto& p : g->points) p.output = {-1, -1}; }
int tb_valid(Graph* g) {
    for (const auto& p : g->points) if (p.output != p.pos) return 0;
    return 1;
}
}

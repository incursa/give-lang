#include <charconv>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <fstream>
#include <iostream>
#include <mutex>
#include <stdexcept>
#include <string_view>
#include <thread>
#include <vector>

using U = std::uint32_t;
using Spin = U (*)(U,U);
extern "C" U ms_Dense(U,U), ms_Pick(U,U,U), ms_Pair(U,U,U), fork_Pair(U,U,U);
extern "C" U ms_Shared(U,U), ms_Unused(U,U), direct_pair(U,U,U), direct_fork(U,U,U), direct_dense(U,U);

// Single submitting caller. One persistent helper, one outstanding job, no
// allocation per submission. Both fork variants pay the same scheduling cost.
namespace {
std::mutex lock;
std::condition_variable changed;
Spin task = nullptr;
U seed, count, answer;
bool stopping = false;
std::uint64_t submitted = 0;

void helper() {
    std::unique_lock guard(lock);
    for (;;) {
        changed.wait(guard, [] { return task || stopping; });
        if (stopping) return;
        auto fn = task;
        const U x = seed, n = count;
        guard.unlock();
        U out = fn(x, n);
        guard.lock();
        answer = out;
        task = nullptr;
        changed.notify_one();
    }
}
}
extern "C" void bench_submit(Spin fn, U x, U n) {
    std::lock_guard guard(lock);
    if (task) std::terminate();
    task = fn; seed = x; count = n;
    ++submitted;
    changed.notify_one();
}
extern "C" U bench_join() {
    std::unique_lock guard(lock);
    changed.wait(guard, [] { return !task; });
    return answer;
}

static U number(std::string_view text) {
    U value;
    auto end = text.data() + text.size();
    auto result = std::from_chars(text.data(), end, value);
    if (result.ec != std::errc() || result.ptr != end) throw std::runtime_error("invalid u32");
    return value;
}

static int kernel(std::string_view mode, U l, U r, U n, U reps) {
    const auto call = mode == "llvm" ? ms_Pair : mode == "llvm2" ? fork_Pair :
                      mode == "cpp" ? direct_pair : mode == "cpp2" ? direct_fork : nullptr;
    if (!call || n > 2147483647u || !reps) return 2;
    const bool parallel = call == fork_Pair || call == direct_fork;
    std::thread worker;
    if (parallel) worker = std::thread(helper);
    const U expected = call(l, r, n); // one untimed call
    U sum = 0;
    const auto start = std::chrono::steady_clock::now();
    for (U i = 0; i < reps; ++i) {
        const U value = call(l, r, n);
        if (value != expected) std::terminate();
        sum += value;
    }
    const auto elapsed = std::chrono::steady_clock::now() - start;
    if (parallel) {
        {
            std::lock_guard guard(lock);
            stopping = true;
            changed.notify_one();
        }
        worker.join();
    }
    std::cout << "{\"rounds\":" << n << ",\"pair\":" << expected << ",\"reps\":" << reps
              << ",\"sum\":" << sum << ",\"submitsIncludingWarmup\":" << submitted
              << ",\"metrics\":{\"batch_ns\":" << std::chrono::duration_cast<std::chrono::nanoseconds>(elapsed).count()
              << "}}\n";
    return 0;
}

static int batch(std::string_view mode, const char *path) {
    const auto score = mode == "llvm" ? ms_Dense : mode == "cpp" ? direct_dense : nullptr;
    std::ifstream file(path, std::ios::binary | std::ios::ate);
    auto size = file.tellg();
    if (!score || size <= 0 || size % 8 != 0) return 2;
    std::vector<unsigned char> data(static_cast<size_t>(size));
    if (!file.seekg(0).read(reinterpret_cast<char*>(data.data()), size)) return 2;
    auto word = [&](size_t i) {
        return U(data[i]) | U(data[i+1]) << 8 | U(data[i+2]) << 16 | U(data[i+3]) << 24;
    };
    U hash = 2166136261u;
    for (size_t i = 0; i < data.size(); i += 8)
        hash = (hash ^ score(word(i), word(i+4))) * 16777619u;
    std::cout << "{\"rows\":" << data.size()/8 << ",\"digest\":" << hash << "}\n";
    return 0;
}

int main(int argc, char **argv) try {
    if (argc == 7 && std::string_view(argv[1]) == "pair")
        return kernel(argv[2], number(argv[3]), number(argv[4]), number(argv[5]), number(argv[6]));
    if (argc == 4 && std::string_view(argv[1]) == "batch") return batch(argv[2], argv[3]);
    if (argc != 2 || std::string_view(argv[1]) != "check") return 2;
    U a, b, n;
    while (std::cin >> a >> b >> n)
        std::cout << ms_Dense(a,b) << ' ' << direct_dense(a,b) << ' ' << ms_Pick(a,a,b) << ' '
                  << ms_Pair(a,b,n) << ' ' << ms_Shared(a,n) << ' ' << ms_Unused(a,n) << '\n';
    return 0;
} catch (const std::exception &e) {
    std::cerr << e.what() << '\n';
    return 1;
}

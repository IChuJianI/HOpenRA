#include <cstdint>
#include <ctime>

// Process-wide and calling-thread CPU clocks for the in-game perf overlay.
// HarmonyOS does not expose /proc/stat to apps, but the POSIX CPU clocks work.
extern "C" int OhosPerfCpu(int64_t* processNs, int64_t* threadNs) {
    if (processNs == nullptr || threadNs == nullptr) {
        return -1;
    }

    timespec processTime{};
    if (clock_gettime(CLOCK_PROCESS_CPUTIME_ID, &processTime) != 0) {
        return -2;
    }

    timespec threadTime{};
    if (clock_gettime(CLOCK_THREAD_CPUTIME_ID, &threadTime) != 0) {
        return -3;
    }

    *processNs = static_cast<int64_t>(processTime.tv_sec) * 1000000000LL + processTime.tv_nsec;
    *threadNs = static_cast<int64_t>(threadTime.tv_sec) * 1000000000LL + threadTime.tv_nsec;
    return 0;
}

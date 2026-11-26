#include "dotnet_host.h"

#include "status.h"

#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <unistd.h>

#include <atomic>
#include <cstdio>
#include <cstring>
#include <string>
#include <thread>

namespace {
std::atomic<bool> g_dotnetStarted{false};

constexpr size_t kProbePage = 4096;

std::string DirName(const std::string& path) {
    const size_t slash = path.rfind('/');
    return slash == std::string::npos ? "" : path.substr(0, slash);
}

// libentry.so lives in the HAP libs dir (/data/storage/el1/bundle/libs/arm64),
// the only place the linker namespace lets the app dlopen .so from.
std::string SelfLibDir() {
    Dl_info info{};
    if (dladdr(reinterpret_cast<void*>(&DotnetStart), &info) == 0 || info.dli_fname == nullptr) {
        return "";
    }
    return DirName(info.dli_fname);
}

void LogMmap(const char* label, void* ptr) {
    if (ptr == MAP_FAILED) {
        StatusLine("probe: %s => MAP_FAILED errno=%d (%s)", label, errno, strerror(errno));
    } else {
        StatusLine("probe: %s => %p", label, ptr);
    }
}

void ProbeAnon(const char* label, int prot) {
    errno = 0;
    void* ptr = mmap(nullptr, kProbePage, prot, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    LogMmap(label, ptr);
    if (ptr != MAP_FAILED) {
        munmap(ptr, kProbePage);
    }
}

void ProbeMprotect(const char* label, int fromProt, int toProt) {
    errno = 0;
    void* ptr = mmap(nullptr, kProbePage, fromProt, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (ptr == MAP_FAILED) {
        LogMmap(label, ptr);
        return;
    }
    errno = 0;
    int rc = mprotect(ptr, kProbePage, toProt);
    StatusLine("probe: %s mprotect rc=%d errno=%d (%s)", label, rc, rc == 0 ? 0 : errno,
               rc == 0 ? "ok" : strerror(errno));
    munmap(ptr, kProbePage);
}

void ProbeExecReserve() {
    // Mirrors CoreCLR's exec-heap: 1 GiB PROT_NONE reserve, then commit one page RWX.
    errno = 0;
    void* reserve = mmap(nullptr, size_t{1} << 30, PROT_NONE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    LogMmap("reserve 1GiB PROT_NONE", reserve);
    if (reserve == MAP_FAILED) {
        return;
    }
    char* page = static_cast<char*>(reserve) + 0x2A000;
    errno = 0;
    int rc = mprotect(page, kProbePage, PROT_READ | PROT_WRITE | PROT_EXEC);
    StatusLine("probe: commit RWX rc=%d errno=%d (%s)", rc, rc == 0 ? 0 : errno,
               rc == 0 ? "ok" : strerror(errno));
    if (rc == 0) {
        memset(page, 0xC3, 64);
    }
    munmap(reserve, size_t{1} << 30);
}

void ProbeFileExec(const std::string& path) {
    const int fd = open(path.c_str(), O_RDWR | O_CREAT | O_TRUNC, 0600);
    if (fd < 0) {
        StatusLine("probe: create %s failed errno=%d (%s)", path.c_str(), errno, strerror(errno));
        return;
    }
    char blob[4096];
    memset(blob, 0xC3, sizeof(blob));
    if (write(fd, blob, sizeof(blob)) != static_cast<ssize_t>(sizeof(blob))) {
        StatusLine("probe: write %s failed errno=%d (%s)", path.c_str(), errno, strerror(errno));
        close(fd);
        return;
    }
    errno = 0;
    void* ptr = mmap(nullptr, sizeof(blob), PROT_READ | PROT_EXEC, MAP_PRIVATE, fd, 0);
    LogMmap("file exec mmap (el2)", ptr);
    if (ptr != MAP_FAILED) {
        munmap(ptr, sizeof(blob));
    }
    close(fd);
    unlink(path.c_str());
}

void ProbeMemfd() {
    using memfd_create_fn = int (*)(const char*, unsigned int);
    auto create = reinterpret_cast<memfd_create_fn>(dlsym(RTLD_DEFAULT, "memfd_create"));
    if (create == nullptr) {
        StatusLine("probe: memfd_create unavailable in libc");
        return;
    }
    errno = 0;
    int fd = create("openra-probe", 0);
    StatusLine("probe: memfd_create fd=%d errno=%d (%s)", fd, fd < 0 ? errno : 0,
               fd < 0 ? strerror(errno) : "ok");
    if (fd >= 0) {
        close(fd);
    }
}

void RunMemoryPolicyProbes(const std::string& supportDir) {
    ProbeAnon("anon RW", PROT_READ | PROT_WRITE);
    ProbeAnon("anon RX", PROT_READ | PROT_EXEC);
    ProbeAnon("anon RWX", PROT_READ | PROT_WRITE | PROT_EXEC);
    ProbeMprotect("anon RW->RX", PROT_READ | PROT_WRITE, PROT_READ | PROT_EXEC);
    ProbeMprotect("anon RW->RWX", PROT_READ | PROT_WRITE, PROT_READ | PROT_WRITE | PROT_EXEC);
    ProbeExecReserve();
    ProbeFileExec(supportDir + "/probe-exec.bin");
    ProbeMemfd();
}

void DotnetThread(std::string root, std::string supportDir, void* nativeWindow, std::string language) {
    if (root.empty()) {
        root = supportDir;
    }
    const std::string tmpDir = supportDir + "/tmp";
    mkdir(supportDir.c_str(), 0700);
    mkdir(tmpDir.c_str(), 0700);
    setenv("TMPDIR", tmpDir.c_str(), 1);

    RunMemoryPolicyProbes(supportDir);

    const std::string libsDir = SelfLibDir();
    if (libsDir.empty()) {
        StatusLine("aot: cannot locate native lib dir");
        return;
    }
    const std::string libPath = libsDir + "/OpenRA.Ohos.Aot.so";
    StatusLine("aot: libs %s", libsDir.c_str());

    errno = 0;
    void* lib = dlopen(libPath.c_str(), RTLD_NOW | RTLD_GLOBAL);
    if (lib == nullptr) {
        StatusLine("aot: dlopen failed: %s", dlerror());
        return;
    }
    StatusLine("aot: loaded %s", libPath.c_str());

    // Preload FreeType so the managed P/Invoke ("freetype6") resolves against this copy.
    const std::string ftPath = libsDir + "/libfreetype6.so";
    void* freetype = dlopen(ftPath.c_str(), RTLD_NOW | RTLD_GLOBAL);
    StatusLine("aot: freetype %s", freetype != nullptr ? "preloaded" : dlerror());

    // Preload the OpenAL shim so the managed P/Invoke ("soft_oal") resolves against this copy.
    const std::string oalPath = libsDir + "/libsoft_oal.so";
    void* oal = dlopen(oalPath.c_str(), RTLD_NOW | RTLD_GLOBAL);
    StatusLine("aot: soft_oal %s", oal != nullptr ? "preloaded" : dlerror());

    // Preload Lua 5.1 so the managed P/Invoke ("lua51") resolves against this copy.
    const std::string luaPath = libsDir + "/liblua51.so";
    void* lua = dlopen(luaPath.c_str(), RTLD_NOW | RTLD_GLOBAL);
    StatusLine("aot: lua51 %s", lua != nullptr ? "preloaded" : dlerror());

    auto start = reinterpret_cast<int (*)(const char*, void*, const char*)>(dlsym(lib, "PalOpenRAStart"));
    if (start == nullptr) {
        StatusLine("aot: PalOpenRAStart missing: %s", dlerror());
        return;
    }
    StatusLine("aot: calling PalOpenRAStart window=%p lang=%s", nativeWindow, language.c_str());
    const int rc = start(supportDir.c_str(), nativeWindow, language.c_str());
    StatusLine("managed: PalOpenRAStart returned %d", rc);
}
}

void DotnetStart(const std::string& root, const std::string& supportDir, void* nativeWindow, const std::string& language) {
    bool expected = false;
    if (!g_dotnetStarted.compare_exchange_strong(expected, true)) {
        StatusLine("aot: already started");
        return;
    }
    std::thread(DotnetThread, root, supportDir, nativeWindow, language).detach();
}
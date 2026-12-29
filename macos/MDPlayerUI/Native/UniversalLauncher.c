// The executable of the universal release app (Contents/MacOS/MDPlayer4Mac).
//
// A .NET single-file executable finds the data appended to it by its offset in the file, so
// two of them cannot be joined with lipo. The app carries both next to this launcher, as
// MDPlayer4Mac-arm64 and MDPlayer4Mac-x86_64. macOS picks the slice of the launcher that fits
// (or the one Rosetta was asked for), and the launcher becomes that executable: the process,
// its arguments and the app bundle stay the same.
#include <limits.h>
#include <mach-o/dyld.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

#if defined(__arm64__)
#define SUFFIX "-arm64"
#elif defined(__x86_64__)
#define SUFFIX "-x86_64"
#else
#error "Unsupported architecture"
#endif

int main(int argc, char **argv)
{
    char raw[PATH_MAX], path[PATH_MAX + sizeof SUFFIX];
    uint32_t size = sizeof raw;
    (void)argc;

    if (_NSGetExecutablePath(raw, &size) != 0 || realpath(raw, path) == NULL) {
        perror("MDPlayer4Mac: cannot find its own path");
        return 1;
    }
    strcat(path, SUFFIX);
    argv[0] = path;
    execv(path, argv);
    perror(path);
    return 1;
}

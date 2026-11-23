// 仅专项验收使用：按精确自建目标注入 rename/read 故障，不进入产品链接。
#define _GNU_SOURCE
#include <dlfcn.h>
#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

int rename(const char *from, const char *to) {
    const char *target = getenv("ENCX_TEST_RENAME_DEST");
    if (target && strcmp(target, to) == 0) { errno = EACCES; return -1; }
    int (*real_rename)(const char *, const char *) = dlsym(RTLD_NEXT, "rename");
    return real_rename(from, to);
}
ssize_t read(int fd, void *buffer, size_t count) {
    const char *target = getenv("ENCX_TEST_READ_TARGET");
    if (target) {
        char name[64], resolved[4096];
        snprintf(name, sizeof(name), "/proc/self/fd/%d", fd);
        ssize_t n = readlink(name, resolved, sizeof(resolved)-1);
        if (n >= 0) {
            resolved[n] = 0;
            if (strcmp(resolved, target) == 0) { errno = EIO; return -1; }
        }
    }
    ssize_t (*real_read)(int, void *, size_t) = dlsym(RTLD_NEXT, "read");
    return real_read(fd, buffer, count);
}

int renameat(int fromfd, const char *from, int tofd, const char *to) {
    const char *target = getenv("ENCX_TEST_RENAME_DEST");
    if (target && strcmp(target, to) == 0) { errno = EACCES; return -1; }
    int (*real_renameat)(int, const char *, int, const char *) = dlsym(RTLD_NEXT, "renameat");
    return real_renameat(fromfd, from, tofd, to);
}
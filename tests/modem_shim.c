/* У pty нет линий DTR/RTS: для теста считаем, что они есть. */
#define _GNU_SOURCE
#include <dlfcn.h>
#include <stdarg.h>
#include <sys/ioctl.h>
int ioctl(int fd, unsigned long rq, ...) {
    va_list a; va_start(a, rq); void *p = va_arg(a, void *); va_end(a);
    if (rq == TIOCMGET) { *(int *)p = TIOCM_DSR | TIOCM_CTS; return 0; }
    if (rq == TIOCMSET || rq == TIOCMBIS || rq == TIOCMBIC) return 0;
    static int (*real)(int, unsigned long, ...);
    if (!real) real = dlsym(RTLD_NEXT, "ioctl");
    return real(fd, rq, p);
}

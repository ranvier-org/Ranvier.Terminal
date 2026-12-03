/* A controlling PTY for native-host tests, including macOS arm64. The F# driver
 * owns the test assertions. This single-threaded process owns fork and exec. */
#define _DEFAULT_SOURCE
#include <errno.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/wait.h>
#include <unistd.h>
#ifdef __APPLE__
#include <util.h>
#else
#include <pty.h>
#endif

static int write_bytes(int fd, const char *data, size_t count) {
    while (count) {
        ssize_t n = write(fd, data, count);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) return -1;
        data += n;
        count -= (size_t)n;
    }
    return 0;
}

static int control(int master, char *line) {
    unsigned short cols, rows;
    if (sscanf(line, "resize %hu %hu", &cols, &rows) == 2) {
        struct winsize size = {0};
        size.ws_col = cols;
        size.ws_row = rows;
        return ioctl(master, TIOCSWINSZ, &size);
    }
    if (strncmp(line, "bytes ", 6) == 0) {
        const char *s = line + 6;
        for (; s[0] && s[0] != '\n'; s += 2) {
            unsigned byte;
            if (strlen(s) < 2 || sscanf(s, "%2x", &byte) != 1) return -1;
            char b = (char)byte;
            if (write_bytes(master, &b, 1) != 0) return -1;
        }
        return 0;
    }
    return -1;
}

int main(int argc, char **argv) {
    if (argc < 4) return 2;
    struct winsize size = {0};
    size.ws_col = (unsigned short)atoi(argv[1]);
    size.ws_row = (unsigned short)atoi(argv[2]);
    int master;
    pid_t child = forkpty(&master, NULL, NULL, &size);
    if (child == -1) { perror("forkpty"); return 1; }
    if (child == 0) { execvp(argv[3], argv + 3); perror("execvp"); _exit(127); }
    setvbuf(stdin, NULL, _IONBF, 0);
    struct pollfd fds[] = {{master, POLLIN, 0}, {STDIN_FILENO, POLLIN, 0}};
    int failed = 0;
    for (;;) {
        int ready = poll(fds, 2, -1);
        if (ready < 0 && errno == EINTR) continue;
        if (ready < 0) { failed = 1; break; }
        if (fds[0].revents) {
            char buffer[65536];
            ssize_t n = read(master, buffer, sizeof buffer);
            if (n < 0 && errno == EINTR) continue;
            if (n <= 0) { if (n < 0 && errno != EIO) failed = 1; break; }
            if (write_bytes(STDOUT_FILENO, buffer, (size_t)n) != 0) { failed = 1; break; }
        }
        if (fds[1].revents) {
            char line[1024];
            if (!fgets(line, sizeof line, stdin) || control(master, line) != 0) { failed = 1; break; }
        }
    }
    close(master);
    if (failed) kill(child, SIGKILL);
    int status;
    while (waitpid(child, &status, 0) < 0) { if (errno != EINTR) return 1; }
    return !failed && WIFEXITED(status) ? WEXITSTATUS(status) : 1;
}

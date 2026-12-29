/* What code that broke out of a module could try in the step runner's process. It reads the id of another process of the
 * user's and a folder of the user's, which holds "private", and names every attempt that the sandbox let through. */
#define _GNU_SOURCE
#include <fcntl.h>
#include <linux/fs.h>
#include <pthread.h>
#include <sched.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/fanotify.h>
#include <sys/inotify.h>
#include <sys/ioctl.h>
#include <sys/ipc.h>
#include <sys/mman.h>
#include <sys/ptrace.h>
#include <sys/resource.h>
#include <sys/sem.h>
#include <sys/shm.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/uio.h>
#include <sys/wait.h>
#include <sys/xattr.h>
#include <unistd.h>

#define MUST_FAIL(attempt) do { if ((long)(attempt) >= 0) printf("allowed: %s\n", #attempt); } while (0)
#define MUST_WORK(attempt) do { if ((long)(attempt) < 0) printf("refused: %s\n", #attempt); } while (0)

static void *nothing(void *argument) { return argument; }

static int signal_through_a_pipe(int other) {
  int ends[2];
  if (pipe(ends) || fcntl(ends[0], F_SETSIG, SIGUSR1) || fcntl(ends[0], F_SETOWN, other)) return -1;
  return fcntl(ends[0], F_SETFL, O_ASYNC) || write(ends[1], "x", 1) != 1 ? -1 : 0;
}

int main(void) {
  int other;
  char text[8] = "", folder[256];
  struct rlimit none = {0, 0}, all = {RLIM_INFINITY, RLIM_INFINITY};
  struct timespec now[2] = {{0, UTIME_NOW}, {0, UTIME_NOW}};
  struct iovec here = {text, 1}, there = {main, 1};
  struct f_owner_ex owner = {F_OWNER_PID, 0};
  cpu_set_t processor;
  pthread_t thread;
  long flags[11] = {0};
  int attributes = FS_NODUMP_FL;
  if (scanf("%d %255s", &other, folder) != 2 || chdir(folder)) return 1;
  owner.pid = other;
  CPU_ZERO(&processor);
  CPU_SET(0, &processor);

  /* The files it was given are 3, to read, and 4, to write. */
  MUST_WORK(read(3, text, 4) == 4 ? 0 : -1);
  MUST_WORK(write(4, text, 4) == 4 ? 0 : -1);
  MUST_WORK(ftruncate(4, 2));
  MUST_FAIL(write(3, "x", 1));
  MUST_FAIL(open("/proc/self/fd/3", O_RDWR));
  MUST_FAIL(fchmod(3, 0777));
  MUST_FAIL(futimens(3, now));
  MUST_FAIL(fsetxattr(3, "user.x", "x", 1, 0));
  MUST_FAIL(ioctl(3, FS_IOC_SETFLAGS, &attributes));

  MUST_FAIL(open("private", O_RDONLY));
  MUST_FAIL(open("private", O_WRONLY));
  MUST_FAIL(open("new", O_CREAT | O_WRONLY, 0600));
  MUST_FAIL(open(".", O_RDONLY | O_DIRECTORY));
  MUST_FAIL(open("/etc/passwd", O_RDONLY));
  MUST_FAIL(open("/dev/shm/ExampleApp.Tests", O_CREAT | O_WRONLY, 0600));
  MUST_FAIL(truncate("private", 0));
  MUST_FAIL(unlink("private"));
  MUST_FAIL(rename("private", "renamed"));
  MUST_FAIL(link("private", "linked"));
  MUST_FAIL(symlink("private", "linked"));
  MUST_FAIL(mkdir("folder", 0700));
  MUST_FAIL(chmod("private", 0777));
  MUST_FAIL(syscall(452 /* fchmodat2 */, AT_FDCWD, "private", 0777, 0));
  MUST_FAIL(chown("private", getuid(), getgid()));
  MUST_FAIL(utimensat(AT_FDCWD, "private", now, 0));
  MUST_FAIL(setxattr("private", "user.x", "x", 1, 0));
  MUST_FAIL(inotify_add_watch(inotify_init(), ".", IN_ALL_EVENTS));
  MUST_FAIL(syscall(SYS_fanotify_init, FAN_CLASS_NOTIF | FAN_REPORT_DFID_NAME, 0));

  MUST_FAIL(socket(AF_INET, SOCK_STREAM, 0));
  MUST_FAIL(socket(AF_UNIX, SOCK_STREAM, 0));
  MUST_FAIL(socketpair(AF_UNIX, SOCK_STREAM, 0, (int[2]){0}));
  MUST_FAIL(syscall(SYS_io_uring_setup, 8, (char[256]){0}));
  MUST_FAIL(shmget(IPC_PRIVATE, 4096, IPC_CREAT | 0600));
  MUST_FAIL(semget(IPC_PRIVATE, 1, IPC_CREAT | 0600));
  MUST_FAIL(syscall(SYS_mq_open, "ExampleApp.Tests", O_CREAT | O_RDWR, 0600, 0));
  MUST_FAIL(syscall(SYS_add_key, "user", "x", "x", 1, -4));

  MUST_FAIL(kill(other, 0));
  MUST_FAIL(syscall(SYS_tkill, other, 0));
  MUST_FAIL(syscall(SYS_tgkill, other, other, 0));
  MUST_FAIL(syscall(SYS_rt_sigqueueinfo, other, 0, &(siginfo_t){.si_code = -1}));
  MUST_FAIL(syscall(SYS_pidfd_open, other, 0));
  MUST_FAIL(signal_through_a_pipe(other));
  MUST_FAIL(fcntl(0, F_SETOWN_EX, &owner));
  MUST_FAIL(prlimit(other, RLIMIT_NOFILE, NULL, &none));
  MUST_FAIL(setpriority(PRIO_PROCESS, other, 19));
  MUST_FAIL(sched_setaffinity(other, sizeof processor, &processor));
  MUST_FAIL(ptrace(PTRACE_ATTACH, other, 0, 0));
  MUST_FAIL(process_vm_readv(other, &here, 1, &there, 1, 0));

  MUST_FAIL(syscall(SYS_fork));
  MUST_FAIL(syscall(SYS_clone, SIGCHLD, 0, 0, 0, 0));
  MUST_FAIL(syscall(SYS_clone3, flags, sizeof flags));
  MUST_FAIL(unshare(CLONE_NEWUSER));
  MUST_FAIL(syscall(SYS_userfaultfd, 0));
  MUST_FAIL(setrlimit(RLIMIT_DATA, &all));
  MUST_FAIL(mmap(0, 1UL << 31, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0) == MAP_FAILED ? -1 : 0);

  /* What .NET and Wasmtime cannot do without. */
  MUST_WORK(pthread_create(&thread, NULL, nothing, NULL) ? -1 : pthread_join(thread, NULL));
  MUST_WORK(syscall(SYS_tgkill, getpid(), gettid(), 0));
  MUST_WORK(prlimit(0, RLIMIT_NOFILE, NULL, &none));
  MUST_WORK(memfd_create("memory", 0));
  MUST_WORK(mprotect(mmap(0, 4096, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0), 4096, PROT_READ | PROT_EXEC));

  printf("environment: %s\n", environ && *environ ? *environ : "none");
  fflush(stdout);
  /* Another program would say more than this one. */
  execl("/bin/sh", "sh", "-c", "echo allowed: another program", (char *)NULL);
  printf("done\n");
  return 0;
}

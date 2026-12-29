/* stepguard: starts the step runner on Linux with nothing but the files it is
 * given. It opens them, gives up every other right and becomes the runner,
 * which could not do it itself: the restrictions bind only the thread that asks
 * for them, and .NET has several from its start.
 *
 *   stepguard                                 only tells whether the kernel can
 *   stepguard <runner> <nice> <data limit> <bytes of the list>
 *
 * The list of the files is the start of its standard input, since a few steps
 * have more files than a program can get as arguments: for each an r or w, its
 * path and a zero byte. The files become the descriptors 3, 4, 5 and so on, in
 * their order, and what follows the list is the runner's. */
#define _GNU_SOURCE
#include <fcntl.h>
#include <linux/audit.h>
#include <linux/filter.h>
#include <linux/landlock.h>
#include <linux/seccomp.h>
#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/prctl.h>
#include <sys/resource.h>
#include <sys/syscall.h>
#include <unistd.h>

/* The app's RunnerExitCodes. */
enum { NO_SANDBOX = 120, NO_FILE = 121, NO_RUNNER = 122 };

/* Landlock covers opening, making and removing files. These calls reach what it
 * leaves out: attributes of files, news of what happens to them, sockets, and
 * other processes with their memory, signals and priorities. */
static const int refused[] = {
  SYS_truncate, SYS_chmod, SYS_fchmod, SYS_fchmodat, SYS_chown, SYS_fchown, SYS_lchown, SYS_fchownat, SYS_utime,
  SYS_utimes, SYS_futimesat, SYS_utimensat, SYS_setxattr, SYS_lsetxattr, SYS_fsetxattr, SYS_removexattr,
  SYS_lremovexattr, SYS_fremovexattr, SYS_inotify_add_watch, SYS_fanotify_init, SYS_fanotify_mark, SYS_ioctl,
  SYS_socket, SYS_socketpair, SYS_io_uring_setup, SYS_shmget, SYS_shmat, SYS_shmctl, SYS_semget, SYS_semop, SYS_semctl, SYS_semtimedop, SYS_msgget, SYS_msgsnd,
  SYS_msgrcv, SYS_msgctl, SYS_mq_open, SYS_mq_unlink, SYS_add_key, SYS_request_key, SYS_keyctl, SYS_fork, SYS_vfork,
  SYS_execveat, SYS_ptrace, SYS_process_vm_readv, SYS_process_vm_writev, SYS_kill, SYS_tkill, SYS_rt_sigqueueinfo,
  SYS_rt_tgsigqueueinfo, SYS_pidfd_open, SYS_pidfd_getfd, SYS_pidfd_send_signal, SYS_setpriority, SYS_ioprio_set,
  SYS_sched_setscheduler, SYS_sched_setparam, SYS_sched_setattr, SYS_sched_setaffinity, SYS_unshare, SYS_setns,
  SYS_mount, SYS_bpf, SYS_perf_event_open, SYS_userfaultfd,
};

enum { REFUSED = sizeof refused / sizeof *refused };

static int fail(int code, const char *what) {
  perror(what);
  return code;
}

/* A path that this system does not have needs no rule. */
static int allow(int rules, const char *path, unsigned long long rights) {
  struct landlock_path_beneath_attr rule = {.allowed_access = rights, .parent_fd = open(path, O_PATH | O_CLOEXEC)};
  int failed;
  if (rule.parent_fd < 0) return 0;
  failed = syscall(SYS_landlock_add_rule, rules, LANDLOCK_RULE_PATH_BENEATH, &rule, 0);
  close(rule.parent_fd);
  return failed;
}

/* Leaves the process the runner, the program that loads it and the system's
 * libraries, to read; of all that it can run only the first two. */
static int restrict_files(const char *runner) {
  const unsigned long long read = LANDLOCK_ACCESS_FS_READ_FILE, run = read | LANDLOCK_ACCESS_FS_EXECUTE;
  /* Every right of Landlock's first version, which each later kernel knows. */
  struct landlock_ruleset_attr handled = {.handled_access_fs = (LANDLOCK_ACCESS_FS_MAKE_SYM << 1) - 1};
  int rules = syscall(SYS_landlock_create_ruleset, &handled, sizeof handled.handled_access_fs, 0);
  int failed = rules < 0 || allow(rules, runner, run) || allow(rules, "/lib64/ld-linux-x86-64.so.2", run)
               || allow(rules, "/etc/ld.so.cache", read) || allow(rules, "/usr/lib", read)
               || allow(rules, "/usr/lib64", read) || allow(rules, "/lib", read) || allow(rules, "/lib64", read)
               || prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) || syscall(SYS_landlock_restrict_self, rules, 0);
  if (rules >= 0) close(rules);
  return failed;
}

static int restrict_calls(void) {
#define ANSWER(value) BPF_STMT(BPF_RET | BPF_K, value)
#define ALLOWED ANSWER(SECCOMP_RET_ALLOW)
#define DENIED ANSWER(SECCOMP_RET_ERRNO | 1 /* EPERM */)
#define UNKNOWN ANSWER(SECCOMP_RET_ERRNO | 38 /* ENOSYS */)
#define LOAD(field) BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, field))
#define UNLESS(test, value, skip) BPF_JUMP(BPF_JMP | test | BPF_K, value, 0, skip)
  const struct sock_filter head[] = {
    /* Calls of 32-bit and x32 programs have numbers of their own. */
    LOAD(arch), BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, AUDIT_ARCH_X86_64, 1, 0), ANSWER(SECCOMP_RET_KILL_PROCESS),
    LOAD(nr), UNLESS(BPF_JGE, 0x40000000, 1), ANSWER(SECCOMP_RET_KILL_PROCESS),
    /* From fchmodat2 on calls are newer than this list, so a new kernel must add nothing. */
    UNLESS(BPF_JGE, 452, 1), UNKNOWN,
    /* clone3 keeps its flags in memory, where no filter sees them, so glibc falls back to clone, which may make threads only. */
    UNLESS(BPF_JEQ, SYS_clone3, 1), UNKNOWN,
    UNLESS(BPF_JEQ, SYS_clone, 4), LOAD(args[0]), UNLESS(BPF_JSET, 0x10000 /* CLONE_THREAD */, 1), ALLOWED, DENIED,
    /* A process may signal its own threads, as abort does, and ask for its own limits. */
    UNLESS(BPF_JEQ, SYS_tgkill, 4), LOAD(args[0]), UNLESS(BPF_JEQ, (unsigned)getpid(), 1), ALLOWED, DENIED,
    UNLESS(BPF_JEQ, SYS_prlimit64, 4), LOAD(args[0]), UNLESS(BPF_JEQ, 0, 1), ALLOWED, DENIED,
    /* A pipe can send any signal to the process that fcntl makes its owner, past every call that signals. */
    UNLESS(BPF_JEQ, SYS_fcntl, 6), LOAD(args[1]), UNLESS(BPF_JEQ, F_SETOWN, 1), DENIED, UNLESS(BPF_JEQ, F_SETOWN_EX, 1),
    DENIED, ALLOWED,
  };
  enum { HEAD = sizeof head / sizeof *head };
  struct sock_filter filter[HEAD + 2 * REFUSED + 1];
  struct sock_fprog program = {.len = sizeof filter / sizeof *filter, .filter = filter};
  int i;
  for (i = 0; i < HEAD; i++) filter[i] = head[i];
  for (i = 0; i < REFUSED; i++) {
    filter[HEAD + 2 * i] = (struct sock_filter)UNLESS(BPF_JEQ, refused[i], 1);
    filter[HEAD + 2 * i + 1] = (struct sock_filter)DENIED;
  }
  filter[HEAD + 2 * REFUSED] = (struct sock_filter)ALLOWED;
  return prctl(PR_SET_SECCOMP, SECCOMP_MODE_FILTER, &program);
}

/* Takes no byte more than the list has. */
static char *read_list(size_t size) {
  char *list = malloc(size + 1);
  size_t done = 0;
  while (list && done < size) {
    ssize_t count = read(STDIN_FILENO, list + done, size - done);
    if (count <= 0) return NULL;
    done += count;
  }
  if (list) list[size] = 0;
  return list;
}

/* The kernel ends the runner first when the computer runs out of memory; a
 * system that does not take the wish ends whom it likes. */
static void volunteer(void) {
  FILE *score = fopen("/proc/self/oom_score_adj", "w");
  if (!score) return;
  fputs("500", score);
  fclose(score);
}

int main(int argc, char **argv) {
  struct rlimit files, data;
  char *list, *file;
  size_t size;
  int nowhere;
  if (syscall(SYS_landlock_create_ruleset, NULL, 0, LANDLOCK_CREATE_RULESET_VERSION) < 1) return fail(NO_SANDBOX, "Landlock");
  if (argc < 5) return 0;

  /* Nothing of the app's comes along, and a step may have more files than the usual limit of descriptors. */
  syscall(SYS_close_range, 3, ~0U, 0);
  if (!getrlimit(RLIMIT_NOFILE, &files)) {
    files.rlim_cur = files.rlim_max;
    setrlimit(RLIMIT_NOFILE, &files);
  }
  size = strtoull(argv[4], NULL, 10);
  if (!(list = read_list(size))) return fail(NO_FILE, "list");
  for (file = list; file < list + size; file += strlen(file) + 1) {
    if (open(file + 1, *file == 'w' ? O_RDWR : O_RDONLY) < 0) return fail(NO_FILE, file + 1);
  }

  volunteer();
  data.rlim_cur = data.rlim_max = strtoull(argv[3], NULL, 10);
  if (setrlimit(RLIMIT_DATA, &data)) return fail(NO_SANDBOX, "limit");
  setpriority(PRIO_PROCESS, 0, atoi(argv[2]));
  /* The app's own error output may be a terminal, which takes typed input from whoever holds it. */
  nowhere = open("/dev/null", O_WRONLY | O_CLOEXEC);
  if (restrict_files(argv[1])) return fail(NO_SANDBOX, "files");
  if (restrict_calls()) return fail(NO_SANDBOX, "calls");
  dup2(nowhere, STDERR_FILENO);
  execl(argv[1], argv[1], (char *)NULL);
  return NO_RUNNER;
}

using Wasmtime;

namespace JustModIt.Manager.StepRunner.Tests.TestSupport;

/// <summary>Modules written as WebAssembly text, so none lies in the repository as bytes.</summary>
internal static class TestModules
{
    /// <summary>
    /// A small tool whose first argument says what it does: <c>write</c> a text to a file, <c>join</c> files into the first one
    /// named, <c>print</c> a text, <c>trap</c>, <c>spin</c> without an end, <c>read</c> the first 4096 bytes of a file and then spin, <c>grow</c>
    /// its memory until it gets no more; <c>late write</c> writes after a while.
    /// </summary>
    public static byte[] Tool { get; } = Module.ConvertText("""
        (module
          (import "wasi_snapshot_preview1" "args_sizes_get" (func $args_sizes_get (param i32 i32) (result i32)))
          (import "wasi_snapshot_preview1" "args_get" (func $args_get (param i32 i32) (result i32)))
          (import "wasi_snapshot_preview1" "path_open" (func $path_open (param i32 i32 i32 i32 i32 i64 i64 i32 i32) (result i32)))
          (import "wasi_snapshot_preview1" "fd_read" (func $fd_read (param i32 i32 i32 i32) (result i32)))
          (import "wasi_snapshot_preview1" "fd_write" (func $fd_write (param i32 i32 i32 i32) (result i32)))
          (import "wasi_snapshot_preview1" "proc_exit" (func $proc_exit (param i32)))
          (memory (export "memory") 2)
          (global $vector i32 (i32.const 0x800))
          (global $result i32 (i32.const 0x900))
          (global $texts i32 (i32.const 0x1000))
          (global $data i32 (i32.const 0x10000))

          (func $check (param $errno i32) (if (local.get $errno) (then (call $proc_exit (local.get $errno)))))
          (func $arg (param $index i32) (result i32) (i32.load (i32.mul (local.get $index) (i32.const 4))))
          (func $length (param $text i32) (result i32) (local $count i32)
            (loop $next
              (if (i32.load8_u (i32.add (local.get $text) (local.get $count)))
                (then (local.set $count (i32.add (local.get $count) (i32.const 1))) (br $next))))
            (local.get $count))
          (func $open (param $path i32) (param $flags i32) (param $rights i64) (result i32)
            (call $check (call $path_open (i32.const 3) (i32.const 0) (local.get $path) (call $length (local.get $path))
              (local.get $flags) (local.get $rights) (i64.const 0) (i32.const 0) (global.get $result)))
            (i32.load (global.get $result)))
          (func $write (param $file i32) (param $data i32) (param $count i32)
            (i32.store (global.get $vector) (local.get $data))
            (i32.store offset=4 (global.get $vector) (local.get $count))
            (call $check (call $fd_write (local.get $file) (global.get $vector) (i32.const 1) (global.get $result))))
          (func $read (param $file i32) (param $count i32) (result i32)
            (i32.store (global.get $vector) (global.get $data))
            (i32.store offset=4 (global.get $vector) (local.get $count))
            (call $check (call $fd_read (local.get $file) (global.get $vector) (i32.const 1) (global.get $result)))
            (i32.load (global.get $result)))

          (func (export "_start") (local $command i32) (local $file i32) (local $input i32) (local $index i32) (local $count i32)
            (call $check (call $args_sizes_get (global.get $result) (global.get $vector)))
            (local.set $count (i32.load (global.get $result)))
            (call $check (call $args_get (i32.const 0) (global.get $texts)))
            (local.set $command (i32.load8_u (call $arg (i32.const 1))))
            (if (i32.eq (local.get $command) (i32.const 0x6c (; late write ;)))
              (then
                (loop $wait (br_if $wait (i32.lt_u (local.tee $index (i32.add (local.get $index) (i32.const 1))) (i32.const 0x40000000))))
                (local.set $command (i32.const 0x77))))
            (if (i32.eq (local.get $command) (i32.const 0x77 (; write ;)))
              (then (call $write (call $open (call $arg (i32.const 2)) (i32.const 9) (i64.const 0x40))
                (call $arg (i32.const 3)) (call $length (call $arg (i32.const 3))))))
            (if (i32.eq (local.get $command) (i32.const 0x70 (; print ;)))
              (then (call $write (i32.const 1) (call $arg (i32.const 2)) (call $length (call $arg (i32.const 2))))))
            (if (i32.eq (local.get $command) (i32.const 0x74 (; trap ;))) (then (unreachable)))
            (if (i32.eq (local.get $command) (i32.const 0x72 (; read ;)))
              (then
                (drop (call $read (call $open (call $arg (i32.const 2)) (i32.const 0) (i64.const 2)) (i32.const 0x1000)))
                (local.set $command (i32.const 0x73))))
            (if (i32.eq (local.get $command) (i32.const 0x73 (; spin ;))) (then (loop $spin (br $spin))))
            (if (i32.eq (local.get $command) (i32.const 0x67 (; grow ;)))
              (then
                (loop $grow (br_if $grow (i32.ne (memory.grow (i32.const 16)) (i32.const -1))))
                (call $proc_exit (i32.const 1))))
            (if (i32.eq (local.get $command) (i32.const 0x6a (; join ;)))
              (then
                (local.set $file (call $open (call $arg (i32.const 2)) (i32.const 9) (i64.const 0x40)))
                (local.set $index (i32.const 3))
                (loop $files
                  (if (i32.lt_u (local.get $index) (local.get $count))
                    (then
                      (local.set $input (call $open (call $arg (local.get $index)) (i32.const 0) (i64.const 2)))
                      (call $write (local.get $file) (global.get $data) (call $read (local.get $input) (i32.const 0x1000)))
                      (local.set $index (i32.add (local.get $index) (i32.const 1)))
                      (br $files))))))))
        """);
}

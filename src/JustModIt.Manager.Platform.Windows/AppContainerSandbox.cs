using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using JustModIt.Manager.Core.Platform;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.JobObjects;
using Windows.Win32.System.Threading;

namespace JustModIt.Manager.Platform.Windows;

/// <summary>
/// Starts the step runner in an AppContainer without any capability, which keeps it from the user's files, the network and other
/// programs, and in a job object, which limits its memory and ends it with this process. It gets its files as open handles, so no
/// folder's rights change and a crash leaves nothing behind.
/// </summary>
/// <param name="instanceName">Names the container, one per app and build.</param>
/// <param name="runner">The step runner's full path.</param>
[SupportedOSPlatform("windows")]
public sealed class AppContainerSandbox(string instanceName, string runner) : IRunnerSandbox
{
    /// <summary>Every Windows that .NET runs on has AppContainers; what keeps one from starting shows at the start.</summary>
    public bool IsAvailable => true;

    /// <summary>Deletes the container's profile, a registry entry and an empty folder that stay between the runs.</summary>
    /// <param name="instanceName">Names the container.</param>
    public static void DeleteProfile(string instanceName) => PInvoke.DeleteAppContainerProfile(ProfileOf(instanceName));

    public SandboxedRunner Start(IReadOnlyList<RunnerFile> files, long memoryLimit, bool isBackground)
    {
        var opened = new List<SafeFileHandle>(files.Count);
        SafeFileHandle? job = null;
        AnonymousPipeServerStream? input = null;
        AnonymousPipeServerStream? output = null;
        try
        {
            foreach (var file in files)
            {
                opened.Add(File.OpenHandle(file.Path, FileMode.Open, file.IsWritten ? FileAccess.ReadWrite : FileAccess.Read,
                    file.IsWritten ? FileShare.ReadWrite : FileShare.Read));
            }

            job = CreateJob(memoryLimit);
            input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            // The shell of some Windows versions, which tests start in the runner's place, ends at once with nowhere to write errors.
            using var errors = File.OpenHandle("NUL", FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Inheritable);
            var started = CreateSuspended(job, input.ClientSafePipeHandle, output.ClientSafePipeHandle, errors,
                isBackground ? PROCESS_CREATION_FLAGS.IDLE_PRIORITY_CLASS : PROCESS_CREATION_FLAGS.BELOW_NORMAL_PRIORITY_CLASS);
            using var process = new SafeProcessHandle(started.hProcess, ownsHandle: true);
            using var thread = new SafeFileHandle(started.hThread, ownsHandle: true);
            input.DisposeLocalCopyOfClientHandle();
            output.DisposeLocalCopyOfClientHandle();
            var running = Process.GetProcessById((int)started.dwProcessId);
            var target = running.SafeHandle;
            // Given to the process itself, no file's handle is ever one that another program started meanwhile could inherit.
            List<long> handles = [.. opened.Select(file => Give(file, target))];
            Check(PInvoke.ResumeThread(thread) != uint.MaxValue);
            return new SandboxedRunner(running, input, output, handles, handle => Close(handle, target), job);
        }
        catch (Win32Exception exception)
        {
            // The job ends a process that got no further.
            job?.Dispose();
            input?.Dispose();
            output?.Dispose();
            throw new RunnerBlockedException($"{runner} did not start: {exception.Message}", exception);
        }
        finally
        {
            opened.ForEach(file => file.Dispose());
        }
    }

    private static string ProfileOf(string instanceName) => $"{instanceName}.StepRunner";

    private static void Check(bool succeeded)
    {
        if (!succeeded)
        {
            throw new Win32Exception();
        }
    }

    private static SafeFileHandle CreateJob(long memoryLimit)
    {
        var job = PInvoke.CreateJobObject(null, null);
        var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            JobMemoryLimit = (nuint)memoryLimit,
            BasicLimitInformation =
            {
                ActiveProcessLimit = 1,
                LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_ACTIVE_PROCESS | JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_JOB_MEMORY
                    | JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION,
            },
        };
        var ui = new JOBOBJECT_BASIC_UI_RESTRICTIONS
        {
            UIRestrictionsClass = JOB_OBJECT_UILIMIT.JOB_OBJECT_UILIMIT_HANDLES | JOB_OBJECT_UILIMIT.JOB_OBJECT_UILIMIT_READCLIPBOARD
                | JOB_OBJECT_UILIMIT.JOB_OBJECT_UILIMIT_WRITECLIPBOARD | JOB_OBJECT_UILIMIT.JOB_OBJECT_UILIMIT_SYSTEMPARAMETERS
                | JOB_OBJECT_UILIMIT.JOB_OBJECT_UILIMIT_DISPLAYSETTINGS | JOB_OBJECT_UILIMIT.JOB_OBJECT_UILIMIT_GLOBALATOMS
                | JOB_OBJECT_UILIMIT.JOB_OBJECT_UILIMIT_DESKTOP | JOB_OBJECT_UILIMIT.JOB_OBJECT_UILIMIT_EXITWINDOWS,
        };
        Check(PInvoke.SetInformationJobObject(job, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation,
            MemoryMarshal.AsBytes(new ReadOnlySpan<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(in limits))));
        Check(PInvoke.SetInformationJobObject(job, JOBOBJECTINFOCLASS.JobObjectBasicUIRestrictions,
            MemoryMarshal.AsBytes(new ReadOnlySpan<JOBOBJECT_BASIC_UI_RESTRICTIONS>(in ui))));
        return job;
    }

    // Opens the file in the runner as it is open here.
    private static long Give(SafeFileHandle file, SafeProcessHandle process)
    {
        using var current = Process.GetCurrentProcess();
        Check(PInvoke.DuplicateHandle(current.SafeHandle, file, process, out var copy, 0, false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS));
        var value = copy.DangerousGetHandle();
        // The number counts in the runner, so closing it here would close something else.
        copy.SetHandleAsInvalid();
        return value;
    }

    // Takes the runner's handle over and closes it here, which fails without harm for a runner that has ended.
    private static void Close(long handle, SafeProcessHandle process)
    {
        using var current = Process.GetCurrentProcess();
        using var file = new SafeFileHandle((nint)handle, ownsHandle: false);
        PInvoke.DuplicateHandle(process, file, current.SafeHandle, out var copy, 0, false, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_CLOSE_SOURCE);
        copy.Dispose();
    }

    private PSID GetContainer()
    {
        var name = ProfileOf(instanceName);
        // Creating it fails when it is there already, which is the usual case.
        return PInvoke.CreateAppContainerProfile(name, name, name, [], out var container).Succeeded
            || PInvoke.DeriveAppContainerSidFromAppContainerName(name, out container).Succeeded
                ? container
                : throw new Win32Exception();
    }

    // Only unsafe code can give Windows the attributes, which it reads through pointers until the process is there.
    private unsafe PROCESS_INFORMATION CreateSuspended(SafeFileHandle job, SafePipeHandle input, SafePipeHandle output,
        SafeFileHandle errors, PROCESS_CREATION_FLAGS priority)
    {
        const int attributeCount = 4;
        var inherited = stackalloc HANDLE[] { (HANDLE)input.DangerousGetHandle(), (HANDLE)output.DangerousGetHandle(), (HANDLE)errors.DangerousGetHandle() };
        var jobHandle = (HANDLE)job.DangerousGetHandle();
        var capabilities = new SECURITY_CAPABILITIES { AppContainerSid = GetContainer() };
        uint noChildProcess = 1;
        nuint size = 0;
        PInvoke.InitializeProcThreadAttributeList(default, attributeCount, 0, &size);
        var list = stackalloc byte[(int)size];
        var attributes = new LPPROC_THREAD_ATTRIBUTE_LIST(list);
        Check(PInvoke.InitializeProcThreadAttributeList(attributes, attributeCount, 0, &size));
        Check(PInvoke.UpdateProcThreadAttribute(attributes, 0, PInvoke.PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES, &capabilities,
            (nuint)sizeof(SECURITY_CAPABILITIES), null, null));
        Check(PInvoke.UpdateProcThreadAttribute(attributes, 0, PInvoke.PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY, &noChildProcess,
            sizeof(uint), null, null));
        Check(PInvoke.UpdateProcThreadAttribute(attributes, 0, PInvoke.PROC_THREAD_ATTRIBUTE_JOB_LIST, &jobHandle, (nuint)sizeof(HANDLE), null, null));
        Check(PInvoke.UpdateProcThreadAttribute(attributes, 0, PInvoke.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, inherited,
            (nuint)(3 * sizeof(HANDLE)), null, null));
        var startup = new STARTUPINFOEXW
        {
            lpAttributeList = attributes,
            StartupInfo =
            {
                cb = (uint)sizeof(STARTUPINFOEXW),
                dwFlags = STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES,
                hStdInput = inherited[0],
                hStdOutput = inherited[1],
                hStdError = inherited[2],
            },
        };
        // The runner needs nothing of the user's environment, but Windows starts no container without the first of these.
        var environment = $"LOCALAPPDATA={Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}\0"
            + $"SystemRoot={Environment.GetFolderPath(Environment.SpecialFolder.Windows)}\0";
        PROCESS_INFORMATION process;
        try
        {
            fixed (char* program = runner, command = $"\"{runner}\"\0".ToCharArray(), variables = environment, folder = Environment.SystemDirectory)
            {
                // A console would need a host of its own, which the container does not let start, so there is none.
                Check(PInvoke.CreateProcess(program, command, null, null, true, PROCESS_CREATION_FLAGS.CREATE_SUSPENDED
                    | PROCESS_CREATION_FLAGS.DETACHED_PROCESS | PROCESS_CREATION_FLAGS.EXTENDED_STARTUPINFO_PRESENT
                    | PROCESS_CREATION_FLAGS.CREATE_UNICODE_ENVIRONMENT | priority, variables, folder, (STARTUPINFOW*)&startup, &process));
            }
        }
        finally
        {
            PInvoke.DeleteProcThreadAttributeList(attributes);
            PInvoke.FreeSid(capabilities.AppContainerSid);
        }

        return process;
    }
}

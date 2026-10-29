using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RoomFlow.AirPlay.Helper;
using static RoomFlow.AirPlay.Containment.WindowsContainmentNative;

namespace RoomFlow.AirPlay.Containment;

// Root-owned, finite inert bootstrap. No Job handle, activation, file input, network or fallback.
[SupportedOSPlatform("windows")]
public static class WindowsInertDescendant
{
    public static async Task CreateAsync(string image, string directory, AccountingBinding binding,
        InertProcessIdentity root, string hash, CancellationToken token)
    {
        long bootstrapStartedAt = Stopwatch.GetTimestamp();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMilliseconds(RetainedTreeContract.BootstrapBudgetMilliseconds));
        using var parent = OpenProcess(QueryAndSynchronize, true, (uint)Environment.ProcessId); Valid(parent);
        if (new InertProcessIdentity((int)GetProcessId(parent), CreationTime(parent)) != root ||
            WaitForSingleObject(parent, 0) != 258) throw new InvalidDataException("Descendant parent changed.");
        string name = "RoomFlow-P03-" + Guid.NewGuid().ToString("N");
        using var current = WindowsIdentity.GetCurrent();
        string sid = current.User?.Value ?? throw new InvalidDataException("Missing current user.");
        Check(ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:P(A;;GA;;;{sid})", 1, out nint sd, out _));
        NamedPipeServerStream pipe;
        try
        {
            var security = new SecurityAttributes { Length = (uint)Marshal.SizeOf<SecurityAttributes>(), Descriptor = sd, Inherit = false };
            var handle = CreateNamedPipeW(@"\\.\pipe\" + name, 3 | 0x40000000 | 0x00080000, 8, 1, 8192, 8192, 0, ref security);
            try { Valid(handle); pipe = new(PipeDirection.InOut, true, false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally { LocalFree(sd); }
        using (pipe)
        {
            nint attributes = 0, handles = 0, environment = 0; bool initialized = false;
            SafeFileHandle? process = null, thread = null;
            InertDescendantReceipt? receipt = null;
            try
            {
                Check(GetHandleInformation(parent, out uint flags));
                if ((flags & 1) == 0) throw new InvalidDataException("Parent handle must be inherited.");
                nuint bytes = 0; InitializeProcThreadAttributeList(0, 1, 0, ref bytes);
                if (bytes is 0 or > 65536) throw new InvalidDataException("Invalid attribute capacity.");
                attributes = Marshal.AllocHGlobal((int)bytes);
                Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref bytes)); initialized = true;
                handles = Marshal.AllocHGlobal(IntPtr.Size); Marshal.WriteIntPtr(handles, parent.DangerousGetHandle());
                Check(UpdateProcThreadAttribute(attributes, 0, HandleList, handles, (nuint)IntPtr.Size, 0, 0));
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string tmp = Path.Combine(directory, "leaf-tmp"); Directory.CreateDirectory(tmp);
                environment = Marshal.StringToHGlobalUni(string.Join('\0', new[] { "COMPlus_EnableDiagnostics=0", "DOTNET_EnableDiagnostics=0",
                    "SystemRoot=" + windows, "TEMP=" + tmp, "TMP=" + tmp, "windir=" + windows }) + "\0\0");
                var arguments = new[] { image, "--leaf", name, parent.DangerousGetHandle().ToInt64().ToString("X", CultureInfo.InvariantCulture), directory };
                var startup = new StartupInfoEx { Startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfoEx>(), Flags = 1 }, Attributes = attributes };
                long started = Stopwatch.GetTimestamp();
                bool success = CreateProcessW(image, new StringBuilder(string.Join(' ', arguments.Select(ContainmentArguments.Quote))), 0, 0, true,
                    RetainedTreeContract.LeafCreationFlags, environment, Path.GetDirectoryName(image)!, ref startup, out var info);
                int error = success ? 0 : Marshal.GetLastWin32Error(); long returned = Stopwatch.GetTimestamp();
                if (!success) throw new System.ComponentModel.Win32Exception(error);
                process = new(info.Process, true); thread = new(info.Thread, true);
                var leaf = new InertProcessIdentity((int)GetProcessId(process), CreationTime(process));
                long retained = Stopwatch.GetTimestamp();
                // Exact membership is verified by the owner using its private Job before accepting the role.
                if (leaf.ProcessId != info.ProcessId || ImagePath(process) != image || ParentPidOf(leaf.ProcessId) != root.ProcessId)
                    throw new InvalidDataException("Descendant identity rejected.");
                if (ResumeThread(thread) == uint.MaxValue) Check(false);
                long resumed = Stopwatch.GetTimestamp();
                await pipe.WaitForConnectionAsync(budget.Token).ConfigureAwait(false);
                Check(GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint peer));
                Check(ProcessIdToSessionId(peer, out uint peerSession)); Check(ProcessIdToSessionId((uint)root.ProcessId, out uint session));
                if (peer != leaf.ProcessId || peerSession != session || WaitForSingleObject(process, 0) != 258)
                    throw new InvalidDataException("Descendant peer rejected.");
                await ClientFirstAdmission.ReadThenVerifySidAsync(pipe, () => pipe.RunAsClient(() =>
                {
                    using var client = WindowsIdentity.GetCurrent(true);
                    if (client?.User?.Value != sid) throw new InvalidDataException("Descendant SID rejected.");
                }), budget.Token).ConfigureAwait(false);
                Guid nonce = Guid.NewGuid();
                foreach (var packet in new[] { new HelperControlPacket(nonce, 1, leaf.ProcessId, HelperControlKind.Hello), new(nonce, 2, leaf.ProcessId, HelperControlKind.Inspect) })
                {
                    await ControlFrame.WriteAsync(pipe, packet.Encode(), budget.Token).ConfigureAwait(false);
                    var reply = HelperControlPacket.Decode(await ControlFrame.ReadAsync(pipe, budget.Token).ConfigureAwait(false));
                    if (reply != (packet.Kind == HelperControlKind.Inspect ? packet with { Kind = HelperControlKind.Inspected } : packet))
                        throw new InvalidDataException("Descendant reply rejected.");
                }
                receipt = new(binding, root, leaf, image, hash, RetainedTreeContract.LeafCreationFlags, 1, true, true, true, 0,
                    started, returned, retained, resumed, Stopwatch.GetTimestamp(), (HelperMilestone)127, false, 0,
                    bootstrapStartedAt, Stopwatch.Frequency, RetainedTreeContract.BootstrapBudgetMilliseconds);
            }
            finally
            {
                thread?.Dispose(); process?.Dispose();
                if (initialized) DeleteProcThreadAttributeList(attributes);
                if (attributes != 0) Marshal.FreeHGlobal(attributes);
                if (handles != 0) Marshal.FreeHGlobal(handles);
                if (environment != 0) Marshal.FreeHGlobal(environment);
            }
            // Failure propagates to the root/owner and its existing bounded whole-Job cleanup.
            if (receipt is null) throw new InvalidDataException("Descendant receipt missing.");
            var completed = receipt with { RootProcessReferencesReleased = true, ReferencesReleasedAt = Stopwatch.GetTimestamp() };
            budget.Token.ThrowIfCancellationRequested();
            if (!RetainedTreeContract.WithinBootstrapBudget(bootstrapStartedAt, Stopwatch.GetTimestamp(),
                Stopwatch.Frequency, completed.BudgetMilliseconds)) throw new TimeoutException("Descendant bootstrap exceeded its original budget.");
            AccountingFiles.Write(directory, "descendant", completed);
        }
    }

    public static async Task<int> RunLeafAsync(string[] args)
    {
        if (args.Length != 4 || args[0] != "--leaf" || !args[1].StartsWith("RoomFlow-P03-", StringComparison.Ordinal) || args[1].Length != 45) return 2;
        using var parent = new SafeFileHandle(new nint(long.Parse(args[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture)), true);
        if (parent.IsInvalid || WaitForSingleObject(parent, 0) != 258) return 2;
        var launch = AccountingFiles.Read<InertLaunchReceipt>(Path.Combine(args[3], "launch.json"));
        var root = new InertProcessIdentity((int)GetProcessId(parent), CreationTime(parent));
        if (launch.Root != root || !ContainmentCasePolicy.ValidRequest(launch.Binding.Request) ||
            !ContainmentCasePolicy.HasDescendant(Enum.Parse<ContainmentCase>(launch.Binding.Request.Case)) ||
            launch.ImagePath != Environment.ProcessPath) return 2;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(1000, limit.Token).ConfigureAwait(false);
        Check(GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server));
        if (server != root.ProcessId || WaitForSingleObject(parent, 0) != 258) return 2;
        await ClientFirstAdmission.SendAsync(pipe, limit.Token).ConfigureAwait(false);
        var hello = HelperControlPacket.Decode(await ControlFrame.ReadAsync(pipe, limit.Token).ConfigureAwait(false));
        if (hello.ProcessId != Environment.ProcessId || hello.RequestId != 1 || hello.Kind != HelperControlKind.Hello) return 2;
        await ControlFrame.WriteAsync(pipe, hello.Encode(), limit.Token).ConfigureAwait(false);
        var inspect = HelperControlPacket.Decode(await ControlFrame.ReadAsync(pipe, limit.Token).ConfigureAwait(false));
        if (inspect != (hello with { Kind = HelperControlKind.Inspect, RequestId = 2 })) return 2;
        await ControlFrame.WriteAsync(pipe, (inspect with { Kind = HelperControlKind.Inspected }).Encode(), limit.Token).ConfigureAwait(false);
        await Task.Delay(Timeout.InfiniteTimeSpan, limit.Token).ConfigureAwait(false);
        return 2;
    }
}

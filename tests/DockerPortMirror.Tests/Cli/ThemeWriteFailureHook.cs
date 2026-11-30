using System.Runtime.InteropServices;

// The .NET host looks for this exact type and method when DOTNET_STARTUP_HOOKS is set.
internal static class StartupHook
{
    public static void Initialize()
    {
        const int fileSizeResource = 1; // RLIMIT_FSIZE on Linux.
        const int fileSizeSignal = 25; // SIGXFSZ on the supported Linux architectures.
        if (signal(fileSizeSignal, (nint)1) == (nint)(-1) || setrlimit(fileSizeResource, [64, 64]) != 0)
            throw new InvalidOperationException("Could not apply the test file-size limit.");
    }

    [DllImport("libc")]
    private static extern nint signal(int number, nint handler);

    [DllImport("libc")]
    private static extern int setrlimit(int resource, nuint[] limits);
}

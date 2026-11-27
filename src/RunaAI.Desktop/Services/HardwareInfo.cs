using System.Management;
using System.Runtime.InteropServices;

namespace RunaAI.Desktop.Services;

public static class HardwareInfo
{
    private const int RelationProcessorCore = 0;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(
        int relationshipType, IntPtr buffer, ref uint returnedLength);

    /// <summary>
    /// One thread per physical core. Measured on a Core Ultra 7 165H (6P+8E+2LP): 6 threads 42 s,
    /// 12 threads 35 s, 16 threads 35 s for the same clip, so efficiency cores help too.
    /// </summary>
    public static int InferenceThreads { get; } = ComputeInferenceThreads();

    public static string CpuName { get; } = Query("SELECT Name FROM Win32_Processor").FirstOrDefault()?.Trim()
        ?? "Unknown CPU";

    public static IReadOnlyList<string> GpuNames { get; } = Query("SELECT Name FROM Win32_VideoController")
        .Where(name => !string.IsNullOrWhiteSpace(name) && !name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase))
        .Select(name => name.Trim())
        .ToList();

    /// <summary>The Vulkan loader ships with GPU drivers; without it the GPU runtime cannot load.</summary>
    public static bool HasVulkan { get; } = DetectVulkan();

    private static bool DetectVulkan()
    {
        if (!NativeLibrary.TryLoad("vulkan-1.dll", out var handle)) return false;
        NativeLibrary.Free(handle);
        return true;
    }

    private static int ComputeInferenceThreads()
    {
        var logical = Environment.ProcessorCount;
        try
        {
            var physicalCores = PhysicalCoreCount();
            if (physicalCores > 0) return Math.Clamp(physicalCores, 2, Math.Max(2, Math.Min(16, logical)));
        }
        catch (Exception exception) when (exception is ExternalException or InvalidOperationException)
        {
        }
        return Math.Clamp(logical / 2, 2, 8);
    }

    private static int PhysicalCoreCount()
    {
        uint length = 0;
        GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref length);
        if (length == 0) return 0;
        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref length)) return 0;
            var cores = 0;
            var offset = 0;
            while (offset < length)
            {
                // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX: Relationship (4), Size (4), ...; one entry per core.
                var size = Marshal.ReadInt32(buffer, offset + 4);
                cores++;
                if (size <= 0) break;
                offset += size;
            }
            return cores;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static List<string> Query(string wql)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(wql);
            return searcher.Get()
                .Cast<ManagementBaseObject>()
                .Select(item => item["Name"]?.ToString() ?? "")
                .ToList();
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

namespace Klipper.Infrastructure.Media;

/// <summary>Computes bounded multi-core thread counts and concurrency limits for media processing.</summary>
public static class MediaThreading
{
    public static int EncoderThreads(int processorCount) =>
        Math.Clamp(Math.Max(1, processorCount), 1, 16);

    public static int EncoderThreads() => EncoderThreads(Environment.ProcessorCount);

    public static int FilterThreads(int processorCount) =>
        Math.Clamp(Math.Max(1, processorCount), 1, 16);

    public static int FilterThreads() => FilterThreads(Environment.ProcessorCount);

    public static int DecoderThreads(int processorCount, int inputCount = 1)
    {
        var cores = Math.Max(1, processorCount);
        var inputs = Math.Max(1, inputCount);
        if (inputs == 1)
            return Math.Clamp(cores, 1, 16);

        var floor = Math.Min(2, cores);
        return Math.Clamp(cores / inputs, floor, 8);
    }

    public static int DecoderThreads(int inputCount = 1) =>
        DecoderThreads(Environment.ProcessorCount, inputCount);

    public static int ParallelTaskLimit(int processorCount, int itemCount) =>
        Math.Clamp(Math.Min(Math.Max(1, processorCount), Math.Max(1, itemCount)), 1, 8);

    public static int ParallelTaskLimit(int itemCount) =>
        ParallelTaskLimit(Environment.ProcessorCount, itemCount);
}

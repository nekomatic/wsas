using System.Buffers;
using System.IO.Pipelines;
using WSAS.Common.Primitives;

namespace WSAS.Core.Services.Experiments;

internal sealed class ExperimentalJsonlPipeline(PipelineOptions options = default)
{
    private readonly PipelineOptions _options = options.Normalize();

    // Uses ValueTask to avoid allocating a Task when execution completes synchronously
    // (e.g., null reader, pre-canceled token, or fully buffered PipeReader via TryRead).
    // Note: Callers must await the returned ValueTask at most once; Task<T> is an equally
    // valid alternative here since ProcessAsync is invoked once per stream.
    public async ValueTask<Result<PipelineError, PipelineSummary>> ProcessAsync(
        PipeReader reader,
        CancellationToken cancellationToken = default)
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (reader is null)
        {
            return PipelineResult.StreamReadFailed<PipelineSummary>("PipeReader cannot be null.");
        }

        var processor = new ExperimentalJsonlProcessor(_options);

        try
        {
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                    return PipelineResult.Canceled<PipelineSummary>();

                if (!reader.TryRead(out ReadResult readResult))
                {
                    try
                    {
                        readResult = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return PipelineResult.Canceled<PipelineSummary>();
                    }
                    catch (IOException ex)
                    {
                        return PipelineResult.StreamReadFailed<PipelineSummary>($"Stream read failed: {ex.Message}");
                    }
                }

                ReadOnlySequence<byte> buffer = readResult.Buffer;

                if (readResult.IsCanceled)
                {
                    reader.AdvanceTo(buffer.Start, buffer.Start);
                    return PipelineResult.Canceled<PipelineSummary>();
                }


                // {"stationName":"Hamburg","temperature":12.0}\n{"stationName":"Ber
                //                                              ^                  ^
                //                                           consumed           examined (buffer.End)
                Result<PipelineError, Unit> chunkResult
                    = processor.ProcessSequence(in buffer, readResult.IsCompleted, out SequencePosition consumed, out SequencePosition examined);

                reader.AdvanceTo(consumed, examined);

                if (chunkResult.TryGetError(out PipelineError error))
                {
                    return error.ToErr<PipelineSummary>();
                }

                if (readResult.IsCompleted)
                {
                    return PipelineResult.Ok(processor.BuildSummary());
                }
            }
        }
        finally
        {
            CompleteQuietly(reader);
        }
    }

    private static void CompleteQuietly(PipeReader reader)
    {
        try
        {
            reader.Complete();
        }
        catch (Exception)
        {
            // Suppress completion exceptions so ProcessAsync always returns Result<PipelineError, PipelineSummary>.
        }
    }
}

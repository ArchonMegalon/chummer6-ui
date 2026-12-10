using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Contracts.Workspaces;

namespace Chummer.Presentation;

/// <summary>Sequential immutable reads. No retries, mutation, or authority downgrade.</summary>
public static class WorkspaceRuleEnvironmentReader
{
    public static async Task<byte[]> ReadAsync(WorkspaceRuleEnvironmentTransfer transfer,
        int advertisedMaxChunks,
        Func<int, int, bool, CancellationToken, Task<WorkspaceRuleEnvironmentReadResult>> read,
        Action requireCurrent, CancellationToken ct, Action<long, int>? progress = null)
    {
        // Zero (including an omitted field on an old Hub) explicitly selects legacy reads.
        // An unknown advertised protocol is not permission to probe or downgrade.
        if (advertisedMaxChunks != 0 && advertisedMaxChunks != WorkspaceRuleEnvironmentReadProtocol.MaxChunks)
            throw new InvalidDataException("Unsupported rule archive read capability.");
        if (transfer.Binding is null || !transfer.IsValid(transfer.Binding.OwnerId,
                transfer.Binding.WorkspaceId.Value, transfer.Binding.ContinuationDigest))
            throw new InvalidDataException("Invalid rule archive descriptor.");
        bool batch = advertisedMaxChunks != 0;
        int limit = batch ? advertisedMaxChunks : 1;
        ct.ThrowIfCancellationRequested();
        requireCurrent();
        byte[] bytes = new byte[transfer.ByteLength];
        bool complete = false;
        try
        {
            for (int index = 0; index < transfer.ChunkCount;)
            {
                ct.ThrowIfCancellationRequested();
                requireCurrent();
                int count = Math.Min(limit, transfer.ChunkCount - index);
                var result = await read(index, count, batch, ct).ConfigureAwait(false);
                byte[]? chunk = result.Bytes;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    requireCurrent();
                    if (!result.Found || result.Index != index || result.Count != count || chunk is null
                        || chunk.Length != WorkspaceRuleEnvironmentReadProtocol.ByteLength(transfer, index, count))
                        throw new InvalidDataException("Invalid rule archive read response.");
                    chunk.CopyTo(bytes, index * WorkspaceRuleEnvironmentTransfer.ChunkBytes);
                    index += count;
                    progress?.Invoke(Math.Min((long)index * WorkspaceRuleEnvironmentTransfer.ChunkBytes, bytes.Length), index);
                }
                finally { if (chunk is not null) CryptographicOperations.ZeroMemory(chunk); }
            }
            ct.ThrowIfCancellationRequested();
            requireCurrent();
            if (!transfer.MatchesBytes(bytes)) throw new InvalidDataException("Rule archive digest mismatch.");
            ct.ThrowIfCancellationRequested();
            requireCurrent();
            complete = true;
            return bytes;
        }
        finally { if (!complete) CryptographicOperations.ZeroMemory(bytes); }
    }
}

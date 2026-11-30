using System.Security.Cryptography;
using Cdax.Kodo.Anchoring;

namespace Bazaar.Server.Security.Tests.Audit.Checkpoints;

/// <summary>
/// Signed checkpoints and anchors written before the Merkle implementations were unified used a level by level tree
/// (leaf 0x00, node 0x01, a last odd node promoted unchanged). This pins that the shared Cdax.Kodo RFC 6962 tree
/// reproduces those roots and proofs byte for byte, using a straight copy of the old algorithm as the oracle.
/// </summary>
public class MerkleEquivalenceTests
{
    private static List<byte[]> Leaves(int count) =>
        Enumerable.Range(0, count).Select(n => SHA256.HashData(BitConverter.GetBytes(n))).ToList();

    private static byte[] Node(byte[] left, byte[] right) => SHA256.HashData([0x01, .. left, .. right]);

    private static List<byte[][]> LegacyLevels(List<byte[]> leaves)
    {
        var level = leaves.Select(l => SHA256.HashData([0x00, .. l])).ToArray();
        var levels = new List<byte[][]> { level };
        while (level.Length > 1)
        {
            var next = new byte[(level.Length + 1) / 2][];
            for (var i = 0; i < next.Length; i++)
            {
                next[i] = (2 * i) + 1 < level.Length ? Node(level[2 * i], level[(2 * i) + 1]) : level[2 * i];
            }

            levels.Add(next);
            level = next;
        }

        return levels;
    }

    private static List<byte[]> LegacyPath(List<byte[][]> levels, int index)
    {
        var siblings = new List<byte[]>();
        var position = index;
        for (var depth = 0; depth < levels.Count - 1; depth++)
        {
            var level = levels[depth];
            if (position % 2 == 1)
            {
                siblings.Add(level[position - 1]);
            }
            else if (position + 1 < level.Length)
            {
                siblings.Add(level[position + 1]);
            }

            position /= 2;
        }

        return siblings;
    }

    [Fact]
    public void Roots_and_proofs_match_the_legacy_audit_encoding_for_sizes_0_to_33()
    {
        for (var size = 0; size <= 33; size++)
        {
            var leaves = Leaves(size);
            var kodo = new MerkleTree(leaves);

            if (size == 0)
            {
                Assert.Equal(SHA256.HashData(ReadOnlySpan<byte>.Empty), kodo.Root());
                continue;
            }

            var levels = LegacyLevels(leaves);
            var legacyRoot = levels[^1][0];
            Assert.Equal(legacyRoot, kodo.Root());
            for (var i = 0; i < size; i++)
            {
                var legacyPath = LegacyPath(levels, i);
                var kodoProof = kodo.InclusionProof(i, size);
                Assert.Equal(legacyPath.Count, kodoProof.Path.Count);
                for (var s = 0; s < legacyPath.Count; s++)
                {
                    Assert.Equal(legacyPath[s], kodoProof.Path[s]);
                }

                Assert.True(MerkleVerifier.VerifyInclusion(leaves[i], kodoProof, legacyRoot), $"size {size} leaf {i}");
            }
        }
    }
}

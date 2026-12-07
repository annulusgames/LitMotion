using Unity.Collections;
using Unity.Burst;
using Unity.Mathematics;
using Unity.Collections.LowLevel.Unsafe;

namespace LitMotion
{
    [BurstCompile]
    internal unsafe static partial class FixedStringHelper
    {
        static readonly char[] LowercaseChars = new char[]
        {
            'a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j', 'k', 'l', 'm', 'n', 'o', 'p', 'q', 'r', 's', 't', 'u', 'v', 'w', 'x', 'y', 'z'
        };
        static readonly char[] UppercaseChars = new char[]
        {
            'A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'I', 'J', 'K', 'L', 'M', 'N', 'O', 'P', 'Q', 'R', 'S', 'T', 'U', 'V', 'W', 'X', 'Y', 'Z'
        };
        static readonly char[] NumeralsChars = new char[]
        {
            '0', '1', '2', '3', '4', '5', '6', '7', '8', '9'
        };
        static readonly char[] AllChars = new char[]
        {
            'a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j', 'k', 'l', 'm', 'n', 'o', 'p', 'q', 'r', 's', 't', 'u', 'v', 'w', 'x', 'y', 'z',
            'A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'I', 'J', 'K', 'L', 'M', 'N', 'O', 'P', 'Q', 'R', 'S', 'T', 'U', 'V', 'W', 'X', 'Y', 'Z',
            '0', '1', '2', '3', '4', '5', '6', '7', '8', '9'
        };

        static bool TryFillAscii<T>(ref T start, ref T end, float t, out T result)
            where T : unmanaged, INativeList<byte>, IUTF8Bytes
        {
            result = default;
            var startLength = start.Length;
            var endLength = end.Length;
            var startBytes = start.GetUnsafePtr();
            var endBytes = end.GetUnsafePtr();
            if (!IsAscii(startBytes, startLength) || !IsAscii(endBytes, endLength)) return false;

            var length = math.max(startLength, endLength);
            var split = math.clamp((int)math.round(length * t), 0, length);
            var prefixLength = math.min(split, endLength);
            var suffixLength = math.max(startLength - split, 0);

            // The slices are disjoint by index, so their total fits in the original capacity.
            result.Length = prefixLength + suffixLength;
            var destination = result.GetUnsafePtr();
            UnsafeUtility.MemCpy(destination, endBytes, prefixLength);
            if (suffixLength > 0)
            {
                UnsafeUtility.MemCpy(destination + prefixLength, startBytes + split, suffixLength);
            }
            return true;
        }

        static bool IsAscii(byte* bytes, int length)
        {
            for (var i = 0; i < length; i++)
            {
                if (bytes[i] >= 0x80) return false;
            }
            return true;
        }

        static char GetScrambleChar(ScrambleMode scrambleMode, ref Random random)
        {
            return scrambleMode switch
            {
                ScrambleMode.None => default,
                ScrambleMode.Uppercase => UppercaseChars[random.NextInt(0, UppercaseChars.Length)],
                ScrambleMode.Lowercase => LowercaseChars[random.NextInt(0, LowercaseChars.Length)],
                ScrambleMode.Numerals => NumeralsChars[random.NextInt(0, NumeralsChars.Length)],
                ScrambleMode.All => AllChars[random.NextInt(0, AllChars.Length)],
                _ => default
            };
        }
    }
}
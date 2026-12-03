namespace GraphStudy;

// The published question keys use Python Random(7).shuffle, including its rejection draws.
internal sealed class Sampling
{
    private readonly uint[] mt = new uint[624];
    private int next = 624;
    public Sampling(uint seed)
    {
        mt[0] = 19650218;
        for (uint i = 1; i < 624; i++) mt[i] = 1812433253u * (mt[i - 1] ^ (mt[i - 1] >> 30)) + i;
        int index = 1;
        for (int k = 0; k < 624; k++)
        {
            mt[index] = (mt[index] ^ ((mt[index - 1] ^ (mt[index - 1] >> 30)) * 1664525u)) + seed;
            if (++index == 624) { mt[0] = mt[623]; index = 1; }
        }
        for (int k = 0; k < 623; k++)
        {
            mt[index] = (mt[index] ^ ((mt[index - 1] ^ (mt[index - 1] >> 30)) * 1566083941u)) - (uint)index;
            if (++index == 624) { mt[0] = mt[623]; index = 1; }
        }
        mt[0] = 0x80000000;
    }
    private uint Word()
    {
        if (next == 624)
        {
            for (int i = 0; i < 624; i++)
            {
                uint y = (mt[i] & 0x80000000) | (mt[(i + 1) % 624] & 0x7fffffff);
                mt[i] = mt[(i + 397) % 624] ^ (y >> 1) ^ ((y & 1) == 0 ? 0 : 0x9908b0df);
            }
            next = 0;
        }
        uint v = mt[next++]; v ^= v >> 11; v ^= (v << 7) & 0x9d2c5680; v ^= (v << 15) & 0xefc60000; return v ^ (v >> 18);
    }
    public T[] Pick<T>(IEnumerable<T> source, int count)
    {
        var items = source.ToArray();
        for (int i = items.Length - 1; i > 0; i--)
        {
            int bits = System.Numerics.BitOperations.Log2((uint)(i + 1)) + 1;
            uint j; do { j = Word() >> (32 - bits); } while (j > i);
            (items[i], items[j]) = (items[j], items[i]);
        }
        return items.Take(count).ToArray();
    }
}

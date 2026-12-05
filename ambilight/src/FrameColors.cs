using System;

namespace QuietAmbilight
{
    internal sealed class FrameColors
    {
        public readonly byte[] R;
        public readonly byte[] G;
        public readonly byte[] B;
        public int Count { get { return R.Length; } }

        public FrameColors(int count)
        {
            if (count < 1) throw new ArgumentOutOfRangeException("count");
            R = new byte[count];
            G = new byte[count];
            B = new byte[count];
        }

        public void Clear()
        {
            Array.Clear(R, 0, R.Length);
            Array.Clear(G, 0, G.Length);
            Array.Clear(B, 0, B.Length);
        }

        public void PaintSides(int top, int right, int bottom, byte level)
        {
            int rightStart = top, bottomStart = top + right, leftStart = bottomStart + bottom;
            for (int i = 0; i < Count; i++)
            {
                R[i] = i < rightStart || i >= leftStart ? level : (byte)0;
                G[i] = (i >= rightStart && i < bottomStart) || i >= leftStart ? level : (byte)0;
                B[i] = i >= bottomStart && i < leftStart ? level : (byte)0;
            }
        }
    }

    internal struct NativeFrame
    {
        public IntPtr Y;
        public IntPtr C;
        public int Width;
        public int Height;
        public int YStride;
        public int CStride;
    }
}

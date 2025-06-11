using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OpenAPIBatchUpdate
{
    // -----------------------------------------------------------------------------
    // Static helpers for binary <-> float[] conversion
    // -----------------------------------------------------------------------------
    public static class VectorBinary
    {
        public static byte[] ToBytes(float[] vec)
        {
            byte[] bytes = new byte[vec.Length * sizeof(float)];
            Buffer.BlockCopy(vec, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        public static float[] FromBytes(byte[] bytes)
        {
            float[] vec = new float[bytes.Length / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, vec, 0, bytes.Length);
            return vec;
        }
    }
}

using UnityEngine;

namespace TlPhone
{
    public static class Baked
    {
        public static byte[] Bytes(string name) => Resources.Load<TextAsset>("Baked/" + name).bytes;
    }
}

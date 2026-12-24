using System.IO;
using UnityEngine;

namespace TlPhone
{
    public static class Log
    {
        static StreamWriter Writer(string file) => new StreamWriter(Path.Combine(Application.persistentDataPath, file), true) { AutoFlush = true };

        public static void Fresh(string file) => File.Delete(Path.Combine(Application.persistentDataPath, file));

        public static void Line(string file, string text)
        {
            using (var writer = Writer(file)) writer.WriteLine(text);
            Debug.Log("TLPHONE " + text);
        }
    }
}

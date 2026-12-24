#if UNITY_ANDROID
using System.IO;
using System.Xml.Linq;
using UnityEditor.Android;

public sealed class ShowOverLockScreen : IPostGenerateGradleAndroidProject
{
    public int callbackOrder => 0;

    public void OnPostGenerateGradleAndroidProject(string path)
    {
        var manifest = Path.Combine(path, "src/main/AndroidManifest.xml");
        var document = XDocument.Load(manifest);
        XNamespace android = "http://schemas.android.com/apk/res/android";
        foreach (var activity in document.Descendants("activity"))
        {
            activity.SetAttributeValue(android + "showWhenLocked", "true");
            activity.SetAttributeValue(android + "turnScreenOn", "true");
        }

        document.Save(manifest);
    }
}
#endif

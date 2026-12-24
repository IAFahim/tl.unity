set -e
W=$HOME/GitHub/_work/phone-tl; name=$1; tlunity=$2; P=$W/$name
[ -d $P ] || bash $W/unity.sh $P $W/$name-create.log -quit -createProject $P
rm -rf $P/Assets/Phone $P/Assets/PhoneEditor
cp -r $W/app/Phone $P/Assets/Phone; cp -r $W/app/Editor $P/Assets/PhoneEditor
if [ $name = tlold ]; then rm $P/Assets/Phone/SpreadProbe.cs; echo 'namespace TlPhone { public sealed class HashChecks { public static void Run() => Log.Line("hash.txt", "HASH RESULT not available on the old engine"); } }' > $P/Assets/Phone/HashChecks.cs; fi
echo "{ \"dependencies\": { \"com.tl.unity\": \"file:$tlunity/com.tl.unity\", \"com.unity.test-framework\": \"$(ls -d $W/../../../Unity/Hub/Editor/7000.0.0a23/Editor/Data/Resources/PackageManager/BuiltInPackages/com.unity.test-framework >/dev/null 2>&1 && python3 -c "import json;print(json.load(open(__import__('os').path.expanduser('~/Unity/Hub/Editor/7000.0.0a23/Editor/Data/Resources/PackageManager/BuiltInPackages/com.unity.test-framework/package.json')))['version'])" || echo 1.4.5)\", \"com.unity.modules.androidjni\": \"1.0.0\" }, \"testables\": [\"com.tl.unity\"] }" > $P/Packages/manifest.json
cat $P/Packages/manifest.json
bash $W/unity.sh $P $W/$name-config.log -quit -buildTarget Android -executeMethod BuildPhone.Configure

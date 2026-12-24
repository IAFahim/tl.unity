W=~/GitHub/_work/phone-tl; A=~/.android-sdk/platform-tools/adb; app=$1; id=com.iafahim.$app
$A install -r $W/$app/Builds/$app.apk | tail -1; $A shell rm -f /sdcard/Android/data/$id/files/hash.txt; $A logcat -c
timeout 1500 $A logcat > $W/hash-$app.log 2>&1 & l=$!; sleep 1
$A shell am start -W -n $id/com.unity3d.player.UnityPlayerGameActivity --es mode hash | grep -E "Status|Error"
for i in $(seq 1 280); do sleep 5; grep -aq "HASH RESULT" $W/hash-$app.log && break; [ -z "$($A shell pidof $id)" ] && echo ended && break; done
kill $l; $A shell cat /sdcard/Android/data/$id/files/hash.txt > $W/hash-$app.txt
echo "lines $(wc -l < $W/hash-$app.txt) same $(grep -c ' same' $W/hash-$app.txt)"; grep DIFFERS $W/hash-$app.txt | cut -c1-260 | head -40; tail -2 $W/hash-$app.txt; grep -aE "Fatal signal|thrown from a job|System\.[A-Za-z]*Exception" $W/hash-$app.log | cut -c1-200 | head; grep -aE "CRASH.*#0[0-9] pc" $W/hash-$app.log | sed 's/.*#/#/' | cut -c1-330 | head

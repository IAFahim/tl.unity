A=~/.android-sdk/platform-tools/adb; app=$1; cells=$2; seconds=$3; hz=${4:-0}; out=$5
mkdir -p $(dirname $out)
$A shell am force-stop com.iafahim.$app
$A shell "rm -f /sdcard/Android/data/com.iafahim.$app/files/speed.txt"
(timeout 7200 $A logcat -c; exec timeout 7200 $A logcat -s Unity) > $out.log 2>&1 & l=$!
$A shell am start -W -n com.iafahim.$app/com.unity3d.player.UnityPlayerGameActivity --es mode speed --es cells $cells --es seconds $seconds --es hz $hz | grep Status
: > $out.heat
while sleep 10; do
  $A shell 'echo "$(date +%T) $(for i in 0 4 5 6 7; do cat /sys/devices/system/cpu/cpu$i/cpufreq/scaling_cur_freq 2>/dev/null || echo -; done | tr "\n" " ") $(dumpsys battery | grep temperature | tr -d " ") $(dumpsys thermalservice | grep -m1 "Thermal Status") $(dumpsys thermalservice | grep -E "mName=(CPU|SKIN|soc|cpu|skin)" | sed -E "s/.*mValue=([0-9.]+).*mName=([^,]+).*/\2=\1/" | sort -u | tr "\n" " ")"' >> $out.heat
  grep -aq "SPEED RESULT" $out.log && break
  [ -z "$($A shell pidof com.iafahim.$app)" ] && echo "app ended without a result" && break
done
kill $l; $A shell "cat /sdcard/Android/data/com.iafahim.$app/files/speed.txt" > $out.txt; cat $out.txt; tail -3 $out.heat

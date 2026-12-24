cd ~/GitHub/_work/phone-tl/fight; A=~/.android-sdk/platform-tools/adb; out=$1; mkdir -p $out; extra="$2"; apk=$3; started=$(date +%s)
$A install -r $apk | tail -1
$A shell dumpsys battery > $out/battery-before.txt
$A shell rm -f /sdcard/Android/data/tl.fight/files/fight.log
$A logcat -c; $A logcat -s Unity CRASH libc > $out/logcat.txt & l=$!; sleep 1
if [ -n "$extra" ]; then $A shell "am start -W -n tl.fight/com.unity3d.player.UnityPlayerGameActivity -e fight '$extra'"; else $A shell am start -W -n tl.fight/com.unity3d.player.UnityPlayerGameActivity; fi | grep Status
: > $out/heat.txt
for i in $(seq 1 400); do sleep 10
 $A shell 'echo "$(date +%T) $(for i in 0 4 5 6 7; do cat /sys/devices/system/cpu/cpu$i/cpufreq/scaling_cur_freq 2>/dev/null || echo -; done | tr "\n" " ") $(dumpsys battery | grep temperature | tr -d " ") $(dumpsys thermalservice | grep -m1 "Thermal Status") rssKb=$(grep VmRSS /proc/$(pidof tl.fight)/status 2>/dev/null | tr -dc 0-9) $(grep MemAvailable /proc/meminfo | tr -s " ")"' >> $out/heat.txt
 grep -aq "FIGHT DONE" $out/logcat.txt && break
 if grep -aq "APP_CMD_STOP" $out/logcat.txt || ! timeout 10 $A get-state >/dev/null 2>&1; then echo "interrupted at $(date +%T)"; kill $l; sleep 60; timeout 20 $A shell am force-stop tl.fight; exit 3; fi
 [ -z "$($A shell pidof tl.fight)" ] && echo "app ended without FIGHT DONE" && $A logcat -d -b crash > $out/crash.txt && break
done; sleep 2; kill $l
$A shell dumpsys battery > $out/battery-after.txt; $A pull /sdcard/Android/data/tl.fight/files/fight.log $out/fight.log | tail -1
grep -c "same as .NET" $out/fight.log; grep DIFFERS $out/fight.log; cat $out/fight.log | cut -c1-420; tail -2 $out/heat.txt

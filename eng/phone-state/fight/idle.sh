A=~/.android-sdk/platform-tools/adb
for i in $(seq 1 1440); do
  s=$(timeout 10 $A shell 'dumpsys window policy 2>/dev/null | grep -m1 -oE "showing=(true|false)"; dumpsys power 2>/dev/null | grep -m1 -E "^ *lastUserActivityTime=" | grep -oE "[0-9]+ ms ago" | cut -d" " -f1' 2>/dev/null | tr '\n' ' ')
  set -- $s
  [ "${2:-0}" -ge 120000 ] && echo "phone free: $1, untouched for $(($2/1000)) s, at $(date +%T)" && exit 0
  sleep 20
done; echo "phone still in use at $(date +%T)"; exit 1

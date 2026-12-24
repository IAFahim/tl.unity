p=$1; log=$2; shift 2
L=$HOME/GitHub/_work/unity.lock
until mkdir $L 2>/dev/null; do sleep 10; done
trap 'rmdir $L' EXIT
nice -n 19 ionice -c3 taskset -c 0-5 timeout -k 30 5400 $HOME/Unity/Hub/Editor/7000.0.0a23/Editor/Unity -batchmode -nographics -projectPath $p -logFile $log "$@"
echo "exit $?"; grep -E 'error CS|BuildFailed|Build Finished|Burst error|Exception' $log | sort | uniq -c | head -20

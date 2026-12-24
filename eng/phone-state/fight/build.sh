F=~/GitHub/_work/phone-tl/fight; W=~/GitHub/_work/phone-tl; cd $F; out=$F/fight-phone; mkdir -p $out
[ -d $F/project ] || bash $W/unity.sh $F/project $F/create.log -quit -createProject $F/project | grep ^exit
nice -n 19 taskset -c 0-5 bash fight-unity/eng/fight/prepare.sh fight-tl $F/project --package $F/fight-unity-fix > $out/prepare.txt 2>&1; echo "prepare $?"; tail -5 $out/prepare.txt
bash $W/unity.sh $F/project $out/build.log -quit -buildTarget Android -executeMethod BuildFight.Android 2>&1 | grep -E "^exit"
grep -hE "FIGHT BUILD|error CS|error TL|Burst error" $out/build.log | sort -u | head -30; ls -la project/Builds; sensors | grep Package

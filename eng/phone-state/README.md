# Phone state hashes and speed

An Android player (IL2CPP, Burst, ARM64) around `com.tl.unity`. `hash` mode compares 240 state checks with the pinned .NET digests, with 4, 1 and 0 workers. One of them runs `KindPackRows.Spread` through Burst with some, but not all, rows hit, which crashed on ARM64 before 97823b17. `speed` mode times the synthetic looping case, for the old engine (06a87de) and the new one.

The scripts expect this layout under `$HOME/GitHub/_work/phone-tl`: `app/Phone` and `app/Editor` from here, the scripts themselves, and worktrees `tl.unity` (the commit to test) and `tl.unity-old` (06a87de). They use Unity 7000.0.0a23 on Linux.

```bash
bash prepare-app.sh tlnew $PWD/tl.unity
bash unity.sh $PWD/tlnew $PWD/tlnew-build.log -buildTarget Android -executeMethod BuildPhone.Android -phoneName tlnew
bash hash.sh tlnew
bash speed.sh tlnew 1000x4,2000x12 15 0 $PWD/speed/new
```

`tlold` with `tl.unity-old` builds the old engine, which has only `speed`. Don't build for Android while something runs on the phone: the build restarts adb. `results` holds the passing hash run and a 15 second speed trial, which is too short to quote as sustained speed.

`fight` holds the scripts that build and run `eng/fight` of branch `claude/project-thread-e2w6dm` on the phone, wait until nobody has touched the phone for two minutes, and stop when the app loses the screen.

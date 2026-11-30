# Demo hub

One scene, **Tl Demos**, with a button per demo scene. A **Tl Demos** button in the top-right corner of every demo brings you back.

1. Import the samples you want (Hello Tl, Many At Once, Force, Events, Crowd and the others) and build each one's scene from its menu.
2. Import **Demo hub**, then `Tl > Samples > Build Demo Hub`. It lists every scene in the imported Tl samples except the ones a SubScene
   loads, writes `Scenes/Tl Demos.unity` and puts the hub first in the build list, then the demos, then the scenes that were there before.
3. Open **Tl Demos**, press Play, click a demo.

The installer in IAFahim/tl (`install/unity.ps1`, `install/unity.sh`) does all of this and runs every demo's test.

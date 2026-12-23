# org.mujoco — embedded copy

Source: https://github.com/google-deepmind/mujoco.git?path=unity#4.2.0 (must match native `Assets/Plugins/MuJoCo/mujoco.dll` 4.2.0).
Embedded because Unity 6000.6/6000.7 promotes some obsolete APIs to compile errors and PoOlympic enables MuJoCo 4.2.0 features. Patches:

1. `Runtime/Components/Shapes/MjMeshFilter.cs:60` — `mesh.GetInstanceID()` → `mesh.GetEntityId()` (debug mesh name only).
2. `Runtime/Components/MjScene.cs:139` — `component.GetInstanceID()` → `component.GetEntityId()` (Unity 6000.7 compile fix).
3. `Runtime/Components/MjGlobalSettings.cs` — added `PrimalNoSlip` (`mjcf` flag `primalnoslip`, default `disable`).
4. `Runtime/Components/Tendons/MjBaseTendon.cs` — added `Limited`, `FrictionLoss`, and `TensionRef` (`limited`, `frictionloss`, `tensionref`).
5. `Runtime/Components/Tendons/MjSpatialTendon.cs` — added `Capstan` on `SpatialTendonEntry` (`capstan` on `<site>` / `<geom>`), and emit `range` when `Limited || RangeUpper > RangeLower`.

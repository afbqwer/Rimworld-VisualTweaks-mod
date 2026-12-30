using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Verse;
using Waylith.Rendering;
using Material = UnityEngine.Material;
using MaterialPropertyBlock = UnityEngine.MaterialPropertyBlock;
using Shader = UnityEngine.Shader;
using Graphics = UnityEngine.Graphics;

namespace VisualTweaks
{
    /// <summary>
    /// Rendering bridge to IsoRim (the isometric 3D camera mod) and to IsoRimZ's
    /// stacked floors (registered with IsoRim as an IFloorLayout). All access is
    /// by reflection: this assembly has no reference to IsoRim and must keep
    /// loading when IsoRim is absent.
    ///
    /// VisualTweaks effects are authored as flat quads on the map plane with a
    /// fake 2D depth-ordering altitude. Under IsoRim the camera is tilted and
    /// the height axis is squashed into drawn space (drawn y = true height /
    /// Api.HeightSquash, plus the stacked floor's own height and row shift), so
    /// raw quads float far overhead, read as cards laid on the ground, or land
    /// on the wrong storey of a multi-floor map.
    ///
    /// This adapter gives every effect the primitives it needs:
    ///   - FlatMatrix / ToDrawn: a horizontal effect pinned to its floor at a
    ///     real height in cells over that floor, placed through DrawnMatrix.
    ///   - TryBeamStrip: a camera-facing 3D strip between two real endpoints
    ///     (the geometry IsoRim itself uses for raised beams, View3D.FacingStrip).
    ///     Shots from people, mechs and turrets run between real launch and hit
    ///     heights (about half a figure above the floor); sky beams run straight
    ///     down a vertical column from SkyTop to their impact.
    ///   - GroundRowLimit: the last map row that is part of the ground storey,
    ///     so full-map field overlays can stay on the ground band of a stacked map.
    ///   - DrawSingleMesh: one draw through the material-property-block overload;
    ///     under IsoRim the matrix is expected in drawn space already.
    ///
    /// Without IsoRim, or with the 3D view off, every helper returns its input
    /// unchanged and the renderers submit exactly the raw call they always made.
    /// </summary>
    internal static class IsoRimAdapter
    {
        // Real-space heights in true cells over the local floor. IsoRim draws a
        // colonist 1.25 cells tall (head centre 0.98, shoulders ~0.8); ProjectZ
        // aims at chest 0.8 and waist 0.5. Ground shots and their hits sit at
        // roughly half a figure's height over the floor they belong to.
        internal const float ShooterHeight = 0.62f;
        internal const float ImpactHeight = 0.55f;
        internal const float GroundLift = 0.08f;
        internal const float HeatGroundLift = 0.03f;
        internal const float HeatPlantLift = 0.22f;
        internal const float FieldLift = 0.10f;
        internal const float SparkHeight = 0.62f;
        internal const float BuildingHitHeight = 0.58f;
        internal const float LeakLift = 0.16f;
        internal const float LeakWallHeight = 0.50f;
        internal const float SkyTop = 200f;

        private static bool resolved;
        private static Type? apiType;
        private static PropertyInfo? viewReadyProp;
        private static PropertyInfo? heightSquashProp;
        private static PropertyInfo? viewPitchProp;
        private static PropertyInfo? viewYawProp;
        private static MethodInfo? drawnMatrixMethod;
        private static Type? skyStrikesType;
        private static MethodInfo? impactAtMethod;

        private static bool floorsResolved;
        private static Type? floorsType;
        private static FieldInfo? floorsOnField;
        private static FieldInfo? groundRowsField;
        private static MethodInfo? drawnPointMethod;

        private static readonly int Params4Id = Shader.PropertyToID("_Params4");
        private static readonly MaterialPropertyBlock propertyBlock = new MaterialPropertyBlock();
        private static Mesh? hemisphere;

        internal static bool Active
        {
            get
            {
                Resolve();
                if (apiType == null)
                {
                    return false;
                }

                try
                {
                    return viewReadyProp?.GetValue(null) is bool on && on;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>True while IsoRim is drawing a map with stacked floors.</summary>
        private static bool FloorsOn
        {
            get
            {
                ResolveFloors();
                if (floorsType == null)
                {
                    return false;
                }

                try
                {
                    return floorsOnField?.GetValue(null) is bool on && on;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Exclusive top row of the ground storey while stacked floors are on; 0
        /// when there are none (whole map is ground). Full-map field quads clamp
        /// their vertices to this row so they stay on the ground band.
        /// </summary>
        internal static int GroundRowLimit
        {
            get
            {
                if (!Active || !FloorsOn)
                {
                    return 0;
                }

                try
                {
                    return groundRowsField?.GetValue(null) is int rows && rows > 0 ? rows : 0;
                }
                catch
                {
                    return 0;
                }
            }
        }

        private static void Resolve()
        {
            if (resolved)
            {
                return;
            }

            resolved = true;

            try
            {
                apiType = Type.GetType("IsoRim.Api, IsoRim", throwOnError: false);
                if (apiType == null)
                {
                    return;
                }

                const BindingFlags pub = BindingFlags.Public | BindingFlags.Static;
                viewReadyProp = apiType.GetProperty("ViewReady", pub);
                heightSquashProp = apiType.GetProperty("HeightSquash", pub);
                viewPitchProp = apiType.GetProperty("ViewPitch", pub);
                viewYawProp = apiType.GetProperty("ViewYaw", pub);
                drawnMatrixMethod = apiType.GetMethod("DrawnMatrix", pub, null, new[] { typeof(Matrix4x4) }, null);

                skyStrikesType = Type.GetType("IsoRim.SkyStrikes, IsoRim", throwOnError: false);
                impactAtMethod = skyStrikesType?.GetMethod("ImpactAt", pub, null, new[] { typeof(Map), typeof(IntVec3) }, null);
            }
            catch (Exception ex)
            {
                VisualTweaksLog.Info("IsoRim adapter could not resolve IsoRim.Api: " + ex.Message);
                apiType = null;
                return;
            }

            VisualTweaksLog.Info(
                "IsoRim adapter resolved (ViewReady=" + (viewReadyProp != null)
                + ", HeightSquash=" + (heightSquashProp != null)
                + ", DrawnMatrix=" + (drawnMatrixMethod != null)
                + ", ViewPitch=" + (viewPitchProp != null)
                + ", ViewYaw=" + (viewYawProp != null)
                + ", SkyImpact=" + (impactAtMethod != null) + ").");
        }

        private static void ResolveFloors()
        {
            if (floorsResolved)
            {
                return;
            }

            floorsResolved = true;
            try
            {
                Type? type = Type.GetType("IsoRim.Floors, IsoRim", throwOnError: false);
                if (type == null)
                {
                    return;
                }

                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                FieldInfo? on = type.GetField("On", flags);
                FieldInfo? groundRows = type.GetField("groundRows", flags);
                MethodInfo? drawn = type.GetMethod("Drawn", flags, null, new[] { typeof(Vector3).MakeByRefType() }, null);
                if (on == null || groundRows == null || drawn == null)
                {
                    return;
                }

                floorsType = type;
                floorsOnField = on;
                groundRowsField = groundRows;
                drawnPointMethod = drawn;
            }
            catch (Exception ex)
            {
                VisualTweaksLog.Info("IsoRim stacked-floor bridge could not resolve IsoRim.Floors: " + ex.Message);
                floorsType = null;
            }
        }

        /// <summary>Drawn-space Y factor: 1/HeightSquash when IsoRim is active, else 1.</summary>
        private static float DrawnYScale()
        {
            if (!Active)
            {
                return 1f;
            }

            try
            {
                if (heightSquashProp?.GetValue(null) is float squash && squash > 0.0001f)
                {
                    return 1f / squash;
                }
            }
            catch
            {
            }

            return 1f;
        }

        private static float Squash()
        {
            float s = DrawnYScale();
            return s > 0.0001f ? 1f / s : 1f;
        }

        /// <summary>
        /// Moves an already-squashed drawn-space point (y = true height / squash,
        /// z = map row) onto the stacked floor of its row: adds the floor's drawn
        /// height and subtracts its row shift, exactly like IsoRim.Floors.Drawn
        /// does for vectors. Ground rows and maps without floors are unchanged.
        /// </summary>
        private static Vector3 PlaceDrawnPoint(Vector3 drawnPoint)
        {
            ResolveFloors();
            if (floorsType == null || !FloorsOn || drawnPointMethod == null)
            {
                return drawnPoint;
            }

            try
            {
                object?[] args = { drawnPoint };
                drawnPointMethod.Invoke(null, args);
                if (args[0] is Vector3 placed)
                {
                    return placed;
                }
            }
            catch
            {
            }

            return drawnPoint;
        }

        /// <summary>Calls IsoRim.Api.DrawnMatrix when available; identity fallback.</summary>
        private static Matrix4x4 Placed(Matrix4x4 drawnSpaceMatrix)
        {
            if (drawnMatrixMethod != null)
            {
                try
                {
                    if (drawnMatrixMethod.Invoke(null, new object[] { drawnSpaceMatrix }) is Matrix4x4 placed)
                    {
                        return placed;
                    }
                }
                catch
                {
                }
            }

            return drawnSpaceMatrix;
        }

        /// <summary>
        /// Maps a true-space matrix (columns in map cells: x, z map cells; y
        /// height over the local floor in cells) into IsoRim's drawn space: Y is
        /// divided by the height squash and the result is placed on the stacked
        /// floor of its translation row through Api.DrawnMatrix. Without IsoRim
        /// the matrix is returned unchanged.
        /// </summary>
        internal static Matrix4x4 ToDrawn(Matrix4x4 trueSpaceMatrix)
        {
            float scale = DrawnYScale();
            if (scale != 1f)
            {
                trueSpaceMatrix = Matrix4x4.Scale(new Vector3(1f, scale, 1f)) * trueSpaceMatrix;
            }

            return Placed(trueSpaceMatrix);
        }

        /// <summary>
        /// Model matrix for a full-map field quad whose vertices are authored in
        /// map cells at a raw 2D altitude. Under IsoRim the raw altitude would
        /// place the sheet at almost zero true height over the ground, so it is
        /// lifted to trueHeight cells over the floor: the model matrix supplies
        /// exactly the drawn-space Y the vertex needs (trueHeight / squash), minus
        /// the raw altitude the mesh already carries. Identity when IsoRim is off.
        /// </summary>
        internal static Matrix4x4 FieldMatrix(float rawAltitude, float trueHeight)
        {
            if (!Active)
            {
                return Matrix4x4.identity;
            }

            float drawnY = trueHeight / Squash();
            return Matrix4x4.Translate(new Vector3(0f, drawnY - rawAltitude, 0f));
        }

        /// <summary>
        /// Drawn-space matrix of a horizontal effect lying on the floor at
        /// (x, z) at a real height over that floor, rotated and scaled in the map
        /// plane. The stock flat path keeps the renderer's original matrix.
        /// </summary>
        internal static Matrix4x4 FlatMatrix(float x, float z, float heightOverFloor, Quaternion rotation, Vector3 scale)
        {
            return ToDrawn(Matrix4x4.TRS(new Vector3(x, heightOverFloor, z), rotation, scale));
        }

        /// <summary>
        /// Camera-facing strip matrix for a beam in drawn space, the same
        /// construction as IsoRim's View3D.FacingStrip / FloorSprays: a plane10
        /// laid from start to end in true space (x, z map cells; y height over
        /// the local floor in cells), its width squared to the camera's line of
        /// sight. Local +Z runs from start to end so along = 0 stays at the muzzle.
        /// Each endpoint is first placed on its own stacked floor (upper storeys
        /// shift north and lift), so a shot between storeys slopes correctly.
        /// stretch lengthens the strip about its midpoint (used to include the
        /// shaders' pad beyond both endpoints). False when IsoRim is not drawing
        /// or the endpoints meet.
        /// </summary>
        internal static bool TryBeamStrip(Vector3 startTrue, Vector3 endTrue, float width, float stretch, out Matrix4x4 drawnMatrix)
        {
            drawnMatrix = Matrix4x4.identity;
            if (!Active)
            {
                return false;
            }

            float s = Squash();
            // Place each endpoint on its own floor; FacingStrip works in true
            // space whose y already carries the floor's height.
            Vector3 aDrawn = PlaceDrawnPoint(new Vector3(startTrue.x, startTrue.y / s, startTrue.z));
            Vector3 bDrawn = PlaceDrawnPoint(new Vector3(endTrue.x, endTrue.y / s, endTrue.z));
            Vector3 a = new Vector3(aDrawn.x, aDrawn.y * s, aDrawn.z);
            Vector3 b = new Vector3(bDrawn.x, bDrawn.y * s, bDrawn.z);

            Vector3 seg = (b - a) * stretch;
            if (seg.sqrMagnitude < 0.0001f)
            {
                return false;
            }

            Vector3 mid = (a + b) * 0.5f;
            float pitch = 65f;
            float yaw = 0f;
            try
            {
                if (viewPitchProp?.GetValue(null) is float p)
                {
                    pitch = p;
                }
                if (viewYawProp?.GetValue(null) is float y)
                {
                    yaw = y;
                }
            }
            catch
            {
            }

            Vector3 view = Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward;
            Vector3 w = Vector3.Cross(seg, view);
            if (w.sqrMagnitude < 0.000001f)
            {
                w = Vector3.Cross(seg, Vector3.up);
            }
            w = w.normalized * width;
            if (Vector3.Dot(Vector3.Cross(seg, w), view) > 0f)
            {
                w = -w;   // face toward the camera
            }

            // Drawn space: y squashed; the floor offset is already in a/b.
            Matrix4x4 strip = default;
            strip.SetColumn(0, new Vector4(w.x, w.y / s, w.z, 0f));
            strip.SetColumn(1, new Vector4(0f, 1f, 0f, 0f));
            strip.SetColumn(2, new Vector4(seg.x, seg.y / s, seg.z, 0f));
            strip.SetColumn(3, new Vector4(mid.x, mid.y / s, mid.z, 1f));
            drawnMatrix = strip;
            return true;
        }

        /// <summary>
        /// Drawn-space strip for a shot fired across the map from a real shooter
        /// (person, mech or turret) at a target: the beam runs from the muzzle
        /// cell at half a figure's height over the shooter's floor to the hit
        /// cell at the impact height over the target's floor. length is the flat
        /// span between the endpoints actually drawn (VGE/VEF beams pass their
        /// edge-extended drawLength); pad is the shader's glow overhang beyond
        /// both ends, which stretches the strip. dirX/dirZ is the horizontal unit
        /// direction from muzzle to target at the strip's middle centerX/centerZ.
        /// False when IsoRim is not drawing.
        internal static bool TryShotStrip(
            float centerX,
            float centerZ,
            float dirX,
            float dirZ,
            float length,
            float pad,
            float width,
            out Matrix4x4 drawnMatrix)
        {
            drawnMatrix = Matrix4x4.identity;
            if (!Active || !(length >= 1e-3f))
            {
                return false;
            }

            Vector3 dir = new Vector3(dirX, 0f, dirZ);
            if (dir.sqrMagnitude < 1e-8f)
            {
                return false;
            }
            dir.Normalize();

            Vector3 mid = new Vector3(centerX, 0f, centerZ);
            Vector3 start = mid - dir * (length * 0.5f);
            Vector3 end = mid + dir * (length * 0.5f);
            Vector3 a = new Vector3(start.x, ShooterHeight, start.z);
            Vector3 b = new Vector3(end.x, ImpactHeight, end.z);
            float stretch = (length + pad * 2f) / length;
            return TryBeamStrip(a, b, width, stretch, out drawnMatrix);
        }

        /// <summary>
        /// Camera-facing card for a radial burst (metal sparks, impact debris):
        /// a plane10 stood up at a real height over the floor, using the same
        /// construction IsoRim uses for upright sprites and puffs
        /// (DrawHook.Transform / Emitters.Stand): translated to the floor-placed
        /// point, Y unsquashed, tilted toward the camera by Pitch - 90 and turned
        /// by Yaw. size is the card's true width and height in cells.
        /// </summary>
        internal static Matrix4x4 CardMatrix(float x, float z, float heightOverFloor, float size)
        {
            float s = Squash();
            float pitch = 65f;
            float yaw = 0f;
            try
            {
                if (viewPitchProp?.GetValue(null) is float p)
                {
                    pitch = p;
                }
                if (viewYawProp?.GetValue(null) is float y)
                {
                    yaw = y;
                }
            }
            catch
            {
            }

            Vector3 drawn = PlaceDrawnPoint(new Vector3(x, heightOverFloor / s, z));
            return Matrix4x4.Translate(drawn)
                * Matrix4x4.Scale(new Vector3(1f, 1f / s, 1f))
                * Matrix4x4.Rotate(Quaternion.Euler(pitch - 90f, yaw, 0f))
                * Matrix4x4.Scale(new Vector3(size, 1f, size));
        }

        /// <summary>
        /// Drawn-space matrix of a vertical sky column over an impact point, the
        /// same construction as IsoRim's SkyStrikes. VerticalMatrix(pivot) turns
        /// the camera's up-the-screen axis straight up about the world vertical;
        /// the quad then stands at the impact with local +Z pointing up. The beam
        /// shaders number "along" from the sky entry (0) down to the impact (L),
        /// so the quad is turned half a turn about local Y and laid from the sky
        /// side down onto the pivot: local z = +L/2 (the impact end) sits pad
        /// below the pivot, local z = -L/2 (the sky entry) stands L + pad above.
        /// impactTrue is (map x, true height of the impact over the ground, map z
        /// already shifted onto the ground rows). yawDegrees is vanilla's beam
        /// angle, the lean about the world vertical.
        /// </summary>
        internal static Matrix4x4 OrbitalColumn(Vector3 impactTrue, float yawDegrees, float quadWidth, float drawLength, float pad)
        {
            float s = Squash();
            float viewYaw = 0f;
            try
            {
                if (viewYawProp?.GetValue(null) is float y)
                {
                    viewYaw = y;
                }
            }
            catch
            {
            }

            // Keep the vanilla MetaOverlays offset IsoRim uses for the pivot so
            // the column sorts with other overlay draws in drawn space.
            float pivotDrawnY = AltitudeLayer.MetaOverlays.AltitudeFor() + impactTrue.y / s;
            Vector3 pivot = new Vector3(impactTrue.x, pivotDrawnY, impactTrue.z);

            Matrix4x4 vertical = Matrix4x4.Translate(pivot)
                * Matrix4x4.Scale(new Vector3(1f, 1f / s, 1f))
                * Matrix4x4.Rotate(Quaternion.Euler(-90f, viewYaw, 0f))
                * Matrix4x4.Translate(-pivot);

            Matrix4x4 stand = vertical * Matrix4x4.Translate(pivot) * Matrix4x4.Rotate(Quaternion.Euler(0f, yawDegrees, 0f));
            // Turn the quad half a turn about its local Y so its +Z (the shader's
            // along axis) points from the sky entry down toward the impact. In
            // the flipped frame local z runs -half..+half for along..-pad..L+pad;
            // after the turn local -z is world-up, so translating by -half keeps
            // the impact end (local +z = half -> world z = half - half = 0) exactly
            // on the pivot and the sky entry L + pad above it.
            float half = drawLength * 0.5f;
            return stand
                * Matrix4x4.Rotate(Quaternion.Euler(0f, 180f, 0f))
                * Matrix4x4.Translate(new Vector3(0f, 0f, -half))
                * Matrix4x4.Scale(new Vector3(quadWidth, 1f, drawLength + pad * 2f));
        }

        /// <summary>
        /// Impact height over the ground for an orbital beam at a map cell: the
        /// top of the built column there (IsoRim SkyStrikes.ImpactAt) when stacked
        /// floors are on, else 0. rowShift is how many rows below the cell the
        /// drawn column stands.
        /// </summary>
        internal static void OrbitalImpact(Map? map, IntVec3 cell, out float height, out int rowShift, out bool shown)
        {
            height = 0f;
            rowShift = 0;
            shown = true;
            if (map == null || !Active || impactAtMethod == null)
            {
                return;
            }

            try
            {
                object? impact = impactAtMethod.Invoke(null, new object[] { map, cell });
                if (impact == null)
                {
                    return;
                }
                Type t = impact.GetType();
                if (t.GetField("height")?.GetValue(impact) is float h)
                {
                    height = h;
                }
                if (t.GetField("shift")?.GetValue(impact) is int shift)
                {
                    rowShift = shift;
                }
                if (t.GetField("shown")?.GetValue(impact) is bool isShown)
                {
                    shown = isShown;
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// One single-mesh draw. Without IsoRim this is the stock Waylith
        /// DrawPropertyBlock overload the renderers always used. Under IsoRim the
        /// block is copied into a UnityEngine.MaterialPropertyBlock and the matrix
        /// (already in drawn space) is submitted through Graphics.DrawMesh; the
        /// result is already placed on its floor so the floors' own mapping is
        /// bypassed for the call.
        /// </summary>
        internal static void DrawSingleMesh(
            Mesh mesh,
            Matrix4x4 matrix,
            Material material,
            int layer,
            Camera? camera,
            int submeshIndex,
            DrawPropertyBlock properties)
        {
            if (!Active)
            {
                Graphics.DrawMesh(mesh, matrix, material, layer, camera, submeshIndex, properties);
                return;
            }

            FillPropertyBlock(properties);
            Graphics.DrawMesh(mesh, matrix, material, layer, camera, submeshIndex, propertyBlock);
        }

        /// <summary>
        /// Draws one dome surface. Under IsoRim (3D view on) the material is
        /// submitted on a real hemisphere in drawn space at the shield's position
        /// and radius; otherwise the stock flat quad is submitted unchanged.
        /// </summary>
        internal static void DrawDome(
            Matrix4x4 quadMatrix,
            float radius,
            Material material,
            int layer,
            Camera? camera,
            int submeshIndex,
            DrawPropertyBlock properties)
        {
            Resolve();

            if (Active && radius > 0.0001f)
            {
                try
                {
                    Mesh? mesh = GetHemisphere();
                    if (mesh != null)
                    {
                        FillPropertyBlock(properties);

                        Vector3 origin = quadMatrix.GetColumn(3);
                        float yScale = DrawnYScale();

                        // True-space dome: base on the floor at (x, 0, z), radius R
                        // horizontally and in true height. In IsoRim's drawn space Y
                        // is divided by HeightSquash, and DrawnMatrix moves the whole
                        // matrix onto the stacked floor of its row (and by the
                        // layout's offset while a thing is being drawn).
                        Matrix4x4 domeMatrix = Matrix4x4.Translate(new Vector3(origin.x, 0f, origin.z))
                            * Matrix4x4.Scale(new Vector3(radius, radius * yScale, radius));

                        domeMatrix = Placed(domeMatrix);

                        // DrawnMatrix moves an upper-floor dome onto its stacked
                        // floor (shifting z and lifting y). The shader compares
                        // vWorld.xz against _Params4.xy, so the centre uniform must
                        // follow the placed origin by the same x/z delta.
                        if (propertyBlock.TryGetVector(Params4Id, out UnityEngine.Vector4 centreParam))
                        {
                            Vector3 placedOrigin = domeMatrix.GetColumn(3);
                            float dx = placedOrigin.x - origin.x;
                            float dz = placedOrigin.z - origin.z;
                            if (dx != 0f || dz != 0f)
                            {
                                centreParam.x += dx;
                                centreParam.y += dz;
                                propertyBlock.SetVector(Params4Id, centreParam);
                            }
                        }

                        Graphics.DrawMesh(
                            mesh,
                            domeMatrix,
                            material,
                            layer,
                            camera,
                            submeshIndex,
                            propertyBlock);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    VisualTweaksLog.Info("IsoRim dome submit fell back to flat quad: " + ex.Message);
                }
            }

            Graphics.DrawMesh(
                MeshPool.plane10,
                quadMatrix,
                material,
                layer,
                camera,
                submeshIndex,
                properties);
        }

        /// <summary>
        /// Copies the renderer's per-draw DrawPropertyBlock (Waylith's lightweight
        /// span) into the UnityEngine.MaterialPropertyBlock that IsoRim's dome path
        /// passes to Graphics.DrawMesh. Material-level uniforms (ridge weights, hex
        /// map texture, ...) stay on the Material itself and are unchanged.
        /// </summary>
        private static void FillPropertyBlock(DrawPropertyBlock block)
        {
            propertyBlock.Clear();
            int count = block.Count;
            for (int i = 0; i < count; i++)
            {
                DrawProperty p = block.Properties[i];
                switch (p.Type)
                {
                    case DrawPropertyType.Vector:
                        propertyBlock.SetVector(p.PropertyId, new UnityEngine.Vector4(
                            p.VectorValue.X, p.VectorValue.Y, p.VectorValue.Z, p.VectorValue.W));
                        break;
                    case DrawPropertyType.Color:
                        propertyBlock.SetColor(p.PropertyId, new Color(
                            p.VectorValue.X, p.VectorValue.Y, p.VectorValue.Z, p.VectorValue.W));
                        break;
                    case DrawPropertyType.Float:
                        propertyBlock.SetFloat(p.PropertyId, p.FloatValue);
                        break;
                    case DrawPropertyType.Int:
                        propertyBlock.SetInt(p.PropertyId, p.IntValue);
                        break;
                }
            }
        }

        /// <summary>
        /// Unit hemisphere, radius 1, apex +Y, base on the XZ plane. Ten rings and
        /// 48 segments give a smooth silhouette at shield sizes from 5 to 37 cells.
        /// Bounds are widened to the full unit cube so frustum culling keeps it.
        /// </summary>
        private static Mesh? GetHemisphere()
        {
            if (hemisphere != null)
            {
                return hemisphere;
            }

            const int rings = 10;
            const int segments = 48;
            List<Vector3> vertices = new List<Vector3>((rings + 1) * (segments + 1));
            List<int> triangles = new List<int>(rings * segments * 6);

            for (int r = 0; r <= rings; r++)
            {
                float a = r / (float)rings * Mathf.PI * 0.5f;
                float rim = Mathf.Sin(a);
                float y = Mathf.Cos(a);
                for (int k = 0; k <= segments; k++)
                {
                    float b = k / (float)segments * Mathf.PI * 2f;
                    vertices.Add(new Vector3(Mathf.Cos(b) * rim, y, Mathf.Sin(b) * rim));
                }
            }

            int row = segments + 1;
            for (int r = 0; r < rings; r++)
            {
                for (int k = 0; k < segments; k++)
                {
                    int a0 = r * row + k;
                    int a1 = a0 + 1;
                    int b0 = a0 + row;
                    int b1 = b0 + 1;
                    triangles.Add(a0); triangles.Add(a1); triangles.Add(b0);
                    triangles.Add(a1); triangles.Add(b1); triangles.Add(b0);
                }
            }

            try
            {
                Mesh mesh = new Mesh();
                mesh.SetVertices(vertices);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateBounds();
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
                hemisphere = mesh;
            }
            catch (Exception ex)
            {
                VisualTweaksLog.Info("IsoRim hemisphere mesh could not be built: " + ex.Message);
                hemisphere = null;
            }

            return hemisphere;
        }
    }
}

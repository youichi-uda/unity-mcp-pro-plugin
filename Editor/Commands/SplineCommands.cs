using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class SplineCommands : BaseCommand
    {
        private static Type _splineContainerType;
        private static Type _splineType;
        private static Type _bezierKnotType;
        private static Type _float3Type;
        private static Type _quaternionMathType;
        private static Type _splineExtrudeType;
        private static bool _splinePackageChecked;
        private static bool _splinePackageAvailable;

        public static void Register(CommandRouter router)
        {
            router.Register("create_spline", CreateSpline);
            router.Register("add_spline_knot", AddSplineKnot);
            router.Register("set_spline_knot", SetSplineKnot);
            router.Register("get_spline_info", GetSplineInfo);
            router.Register("extrude_spline_mesh", ExtrudeSplineMesh);
        }

        private static bool EnsureSplinePackage()
        {
            if (_splinePackageChecked) return _splinePackageAvailable;

            _splinePackageChecked = true;

            _splineContainerType = FindType("UnityEngine.Splines.SplineContainer");
            _splineType = FindType("UnityEngine.Splines.Spline");
            _bezierKnotType = FindType("UnityEngine.Splines.BezierKnot");
            _float3Type = FindType("Unity.Mathematics.float3");
            _quaternionMathType = FindType("Unity.Mathematics.quaternion");
            _splineExtrudeType = FindType("UnityEngine.Splines.SplineExtrude");

            _splinePackageAvailable = _splineContainerType != null && _splineType != null && _bezierKnotType != null;
            return _splinePackageAvailable;
        }

        private static Type FindType(string fullName)
        {
            foreach (var asm in AssemblyCompat.GetAssemblies())
            {
                var t = asm.GetType(fullName);
                if (t != null) return t;
            }
            return null;
        }

        private static object CreateFloat3(float x, float y, float z)
        {
            if (_float3Type != null)
                return Activator.CreateInstance(_float3Type, x, y, z);
            return new Vector3(x, y, z);
        }

        private static Vector3 ParseVec3(string s)
        {
            return TypeParser.ParseVector3(s);
        }

        private static object CreateBezierKnot(Vector3 position, Vector3? tangentIn = null, Vector3? tangentOut = null)
        {
            var pos = CreateFloat3(position.x, position.y, position.z);
            var tIn = tangentIn.HasValue
                ? CreateFloat3(tangentIn.Value.x, tangentIn.Value.y, tangentIn.Value.z)
                : CreateFloat3(0, 0, 0);
            var tOut = tangentOut.HasValue
                ? CreateFloat3(tangentOut.Value.x, tangentOut.Value.y, tangentOut.Value.z)
                : CreateFloat3(0, 0, 0);

            // BezierKnot(float3 position, float3 tangentIn, float3 tangentOut, quaternion rotation)
            var identityQuat = _quaternionMathType != null
                ? _quaternionMathType.GetField("identity", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                : null;

            if (identityQuat != null)
                return Activator.CreateInstance(_bezierKnotType, pos, tIn, tOut, identityQuat);
            else
                return Activator.CreateInstance(_bezierKnotType, pos, tIn, tOut);
        }

        private static object CreateSpline(Dictionary<string, object> p)
        {
            if (!EnsureSplinePackage())
                throw new InvalidOperationException("Unity Splines package (com.unity.splines) is not installed. Please install it via Package Manager.");

            string name = GetStringParam(p, "name", "Spline");
            var knotStrings = GetStringListParam(p, "knots");
            bool closed = GetBoolParam(p, "closed");
            string tangentMode = GetStringParam(p, "tangent_mode", "AutoSmooth");

            if (knotStrings == null || knotStrings.Length == 0)
                throw new ArgumentException("knots array is required and must contain at least one position");

            var points = knotStrings.Select(ParseVec3).ToArray();
            ReadTangentMode(tangentMode);

            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "MCP: Create Spline");
            int count = AddSpline(go, points, closed, tangentMode);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", name },
                { "path", GetGameObjectPath(go) },
                { "knotCount", count },
                { "closed", closed },
                { "tangentMode", tangentMode }
            };
        }

        /// <summary>
        /// Gives the object a SplineContainer with one spline through the points (local
        /// positions) and returns how many knots it has.
        /// </summary>
        public static int AddSpline(GameObject go, Vector3[] points, bool closed, string tangentMode)
        {
            if (!EnsureSplinePackage())
                throw new InvalidOperationException("Unity Splines package (com.unity.splines) is not installed. Please install it via Package Manager.");

            var spline = GetSplineFromContainer(go.AddComponent(_splineContainerType));
            var add = _splineType.GetMethod("Add", new[] { _bezierKnotType });
            var clear = _splineType.GetMethod("Clear", Type.EmptyTypes);
            if (add == null || clear == null)
                throw new InvalidOperationException("This version of the Splines package is not supported: Spline.Add was not found");

            clear.Invoke(spline, null);
            foreach (var point in points) add.Invoke(spline, new[] { CreateBezierKnot(point) });
            Member.Set(spline, "Closed", closed);

            // Knots come in without tangents, which is a polyline until a mode is applied.
            foreach (string mode in ReadTangentMode(tangentMode)) SetTangentMode(spline, mode);

            EditorUtility.SetDirty(go);
            return (int)Member.Get(spline, "Count");
        }

        /// <summary>The Unity tangent modes to apply, in order, for a tangent_mode argument.</summary>
        public static string[] ReadTangentMode(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "autosmooth": return new[] { "AutoSmooth" };
                case "linear": return new[] { "Linear" };
                // Handles to edit by hand: start from the smooth curve, then free them.
                case "bezier":
                case "mirrored": return new[] { "AutoSmooth", "Mirrored" };
                case "continuous": return new[] { "AutoSmooth", "Continuous" };
                case "broken": return new[] { "AutoSmooth", "Broken" };
                default:
                    throw new ArgumentException($"Unknown tangent_mode: {name}. Use: AutoSmooth, Linear, Bezier, Mirrored, Continuous, Broken");
            }
        }

        private static void SetTangentMode(object spline, string mode)
        {
            var modeType = FindType("UnityEngine.Splines.TangentMode");
            var set = modeType == null ? null : _splineType.GetMethod("SetTangentMode", new[] { modeType });
            if (set != null)
            {
                set.Invoke(spline, new[] { Enum.Parse(modeType, mode) });
                return;
            }
            // Splines 1.x has one type for the whole spline.
            var editType = _splineType.GetProperty("EditType");
            if (editType == null)
                throw new InvalidOperationException("This version of the Splines package is not supported: SetTangentMode was not found");
            editType.SetValue(spline, Enum.Parse(editType.PropertyType,
                mode == "AutoSmooth" ? "CatmullRom" : mode == "Linear" ? "Linear" : "Bezier"));
        }

        private static object AddSplineKnot(Dictionary<string, object> p)
        {
            if (!EnsureSplinePackage())
                throw new InvalidOperationException("Unity Splines package (com.unity.splines) is not installed.");

            string target = GetStringParam(p, "target");
            string posStr = GetStringParam(p, "position");
            int index = GetIntParam(p, "index", -1);
            string tangentInStr = GetStringParam(p, "tangent_in");
            string tangentOutStr = GetStringParam(p, "tangent_out");

            if (string.IsNullOrEmpty(target))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(posStr))
                throw new ArgumentException("position is required");

            var go = FindGameObject(target);
            var container = go.GetComponent(_splineContainerType);
            if (container == null)
                throw new ArgumentException($"No SplineContainer found on: {target}");

            RecordUndo((UnityEngine.Object)container, "Add Spline Knot");

            var spline = GetSplineFromContainer(container);
            var pos = ParseVec3(posStr);
            Vector3? tIn = !string.IsNullOrEmpty(tangentInStr) ? ParseVec3(tangentInStr) : (Vector3?)null;
            Vector3? tOut = !string.IsNullOrEmpty(tangentOutStr) ? ParseVec3(tangentOutStr) : (Vector3?)null;

            var knot = CreateBezierKnot(pos, tIn, tOut);

            var countProp = _splineType.GetProperty("Count");
            int currentCount = countProp != null ? (int)countProp.GetValue(spline) : 0;

            if (index >= 0 && index < currentCount)
            {
                var insertMethod = _splineType.GetMethod("Insert", new[] { typeof(int), _bezierKnotType });
                insertMethod?.Invoke(spline, new object[] { index, knot });
            }
            else
            {
                var addMethod = _splineType.GetMethod("Add", new[] { _bezierKnotType });
                addMethod?.Invoke(spline, new[] { knot });
                index = currentCount;
            }

            EditorUtility.SetDirty(go);

            int newCount = countProp != null ? (int)countProp.GetValue(spline) : 0;

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "knotIndex", index },
                { "position", posStr },
                { "totalKnots", newCount }
            };
        }

        private static object SetSplineKnot(Dictionary<string, object> p)
        {
            if (!EnsureSplinePackage())
                throw new InvalidOperationException("Unity Splines package (com.unity.splines) is not installed.");

            string target = GetStringParam(p, "target");
            int knotIndex = GetIntParam(p, "knot_index", -1);
            string posStr = GetStringParam(p, "position");
            string tangentInStr = GetStringParam(p, "tangent_in");
            string tangentOutStr = GetStringParam(p, "tangent_out");
            string rotStr = GetStringParam(p, "rotation");

            if (string.IsNullOrEmpty(target))
                throw new ArgumentException("target is required");
            if (knotIndex < 0)
                throw new ArgumentException("knot_index is required and must be >= 0");

            var go = FindGameObject(target);
            var container = go.GetComponent(_splineContainerType);
            if (container == null)
                throw new ArgumentException($"No SplineContainer found on: {target}");

            RecordUndo((UnityEngine.Object)container, "Set Spline Knot");

            var spline = GetSplineFromContainer(container);

            var countProp = _splineType.GetProperty("Count");
            int count = countProp != null ? (int)countProp.GetValue(spline) : 0;
            if (knotIndex >= count)
                throw new ArgumentException($"knot_index {knotIndex} out of range (spline has {count} knots)");

            // Get current knot via indexer
            var indexer = _splineType.GetProperty("Item");
            var currentKnot = indexer?.GetValue(spline, new object[] { knotIndex });
            if (currentKnot == null)
                throw new InvalidOperationException("Failed to get knot at index");

            // Read current values
            var posField = _bezierKnotType.GetField("Position");
            var tInField = _bezierKnotType.GetField("TangentIn");
            var tOutField = _bezierKnotType.GetField("TangentOut");
            var rotField = _bezierKnotType.GetField("Rotation");

            // Update position
            if (!string.IsNullOrEmpty(posStr))
            {
                var v = ParseVec3(posStr);
                posField?.SetValue(currentKnot, CreateFloat3(v.x, v.y, v.z));
            }

            if (!string.IsNullOrEmpty(tangentInStr))
            {
                var v = ParseVec3(tangentInStr);
                tInField?.SetValue(currentKnot, CreateFloat3(v.x, v.y, v.z));
            }

            if (!string.IsNullOrEmpty(tangentOutStr))
            {
                var v = ParseVec3(tangentOutStr);
                tOutField?.SetValue(currentKnot, CreateFloat3(v.x, v.y, v.z));
            }

            if (!string.IsNullOrEmpty(rotStr) && _quaternionMathType != null)
            {
                // Parse as x,y,z,w quaternion
                var parts = rotStr.Split(',');
                if (parts.Length == 4)
                {
                    float qx = float.Parse(parts[0].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    float qy = float.Parse(parts[1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    float qz = float.Parse(parts[2].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    float qw = float.Parse(parts[3].Trim(), System.Globalization.CultureInfo.InvariantCulture);

                    // Create Unity.Mathematics.quaternion from float4 components
                    var float4Type = FindType("Unity.Mathematics.float4");
                    if (float4Type != null)
                    {
                        var f4 = Activator.CreateInstance(float4Type, qx, qy, qz, qw);
                        var mathQuat = Activator.CreateInstance(_quaternionMathType, f4);
                        rotField?.SetValue(currentKnot, mathQuat);
                    }
                }
            }

            // Set the knot back
            indexer?.SetValue(spline, currentKnot, new object[] { knotIndex });

            EditorUtility.SetDirty(go);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "knotIndex", knotIndex },
                { "message", $"Updated knot {knotIndex} on {go.name}" }
            };
        }

        private static object GetSplineInfo(Dictionary<string, object> p)
        {
            if (!EnsureSplinePackage())
                throw new InvalidOperationException("Unity Splines package (com.unity.splines) is not installed.");

            string target = GetStringParam(p, "target");
            if (string.IsNullOrEmpty(target))
                throw new ArgumentException("target is required");

            var go = FindGameObject(target);
            var container = go.GetComponent(_splineContainerType);
            if (container == null)
                throw new ArgumentException($"No SplineContainer found on: {target}");

            var spline = GetSplineFromContainer(container);

            var countProp = _splineType.GetProperty("Count");
            int count = countProp != null ? (int)countProp.GetValue(spline) : 0;

            var closedProp = _splineType.GetProperty("Closed");
            bool closed = closedProp != null && (bool)closedProp.GetValue(spline);

            // Get length via SplineUtility if available
            float length = 0f;
            var getLengthMethod = _splineType.GetMethod("GetLength");
            if (getLengthMethod != null)
            {
                var lengthVal = getLengthMethod.Invoke(spline, null);
                if (lengthVal is float fl) length = fl;
            }

            var knots = new List<object>();
            var indexer = _splineType.GetProperty("Item");
            var posField = _bezierKnotType.GetField("Position");
            var tInField = _bezierKnotType.GetField("TangentIn");
            var tOutField = _bezierKnotType.GetField("TangentOut");

            for (int i = 0; i < count; i++)
            {
                var knot = indexer?.GetValue(spline, new object[] { i });
                if (knot == null) continue;

                var knotInfo = new Dictionary<string, object> { { "index", i } };

                var pos = posField?.GetValue(knot);
                if (pos != null)
                {
                    var xField = pos.GetType().GetField("x");
                    var yField = pos.GetType().GetField("y");
                    var zField = pos.GetType().GetField("z");
                    if (xField != null)
                        knotInfo["position"] = $"{xField.GetValue(pos)},{yField.GetValue(pos)},{zField.GetValue(pos)}";
                }

                var tIn = tInField?.GetValue(knot);
                if (tIn != null)
                {
                    var xField = tIn.GetType().GetField("x");
                    var yField = tIn.GetType().GetField("y");
                    var zField = tIn.GetType().GetField("z");
                    if (xField != null)
                        knotInfo["tangentIn"] = $"{xField.GetValue(tIn)},{yField.GetValue(tIn)},{zField.GetValue(tIn)}";
                }

                var tOut = tOutField?.GetValue(knot);
                if (tOut != null)
                {
                    var xField = tOut.GetType().GetField("x");
                    var yField = tOut.GetType().GetField("y");
                    var zField = tOut.GetType().GetField("z");
                    if (xField != null)
                        knotInfo["tangentOut"] = $"{xField.GetValue(tOut)},{yField.GetValue(tOut)},{zField.GetValue(tOut)}";
                }

                knots.Add(knotInfo);
            }

            return new Dictionary<string, object>
            {
                { "gameObject", go.name },
                { "path", GetGameObjectPath(go) },
                { "knotCount", count },
                { "closed", closed },
                { "length", length },
                { "knots", knots }
            };
        }

        private static object ExtrudeSplineMesh(Dictionary<string, object> p)
        {
            if (!EnsureSplinePackage())
                throw new InvalidOperationException("Unity Splines package (com.unity.splines) is not installed.");

            string target = GetStringParam(p, "target");
            string shape = GetStringParam(p, "shape", "flat");
            float width = GetFloatParam(p, "width", 1f);
            int segments = GetIntParam(p, "segments", 20);
            string materialPath = GetStringParam(p, "material_path");

            if (string.IsNullOrEmpty(target))
                throw new ArgumentException("target is required");

            var go = FindGameObject(target);
            var container = go.GetComponent(_splineContainerType);
            if (container == null)
                throw new ArgumentException($"No SplineContainer found on: {target}");

            shape = shape.ToLowerInvariant();
            if (shape != "tube" && shape != "flat" && shape != "rail")
                throw new ArgumentException($"Unknown shape: {shape}. Use tube, flat or rail.");
            if (width <= 0 || segments < 1) throw new ArgumentException("width must be more than 0 and segments 1 or more");
            Material material = null;
            if (!string.IsNullOrEmpty(materialPath))
            {
                material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                if (material == null) throw new ArgumentException($"Material not found at: {materialPath}. Nothing was made.");
            }
            float length = Convert.ToSingle(_splineContainerType.GetMethod("CalculateLength", Type.EmptyTypes).Invoke(container, null));
            if (length <= 0) throw new ArgumentException("The spline has no length. It needs at least 2 knots at different places.");

            RecordUndo(go, "Extrude Spline Mesh");

            // SplineExtrude only makes round tubes.
            bool usedSplineExtrude = shape == "tube";
            if (usedSplineExtrude && _splineExtrudeType == null)
                throw new InvalidOperationException("This version of the Splines package has no SplineExtrude component, so a tube can't be made. Use flat or rail.");
            string removed = null;

            if (usedSplineExtrude)
            {
                var extrude = go.GetComponent(_splineExtrudeType);
                if (extrude == null) extrude = Undo.AddComponent(go, _splineExtrudeType);
                RecordUndo(extrude, "Extrude Spline Mesh");
                // The names start with a small letter in the first versions of the package.
                void SetExtrude(string name, object value)
                    => Member.Set(extrude, Member.TypeOf(_splineExtrudeType, name) != null ? name : char.ToLowerInvariant(name[0]) + name.Substring(1), value);
                SetExtrude("Container", container);
                // Newer versions can also make roads and squares, and have no public way back to round.
                var profile = _splineExtrudeType.GetProperty("Shape", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (profile != null)
                {
                    var circle = _splineExtrudeType.Assembly.GetType("UnityEngine.Splines.ExtrusionShapes.Circle");
                    if (circle == null || !profile.CanWrite)
                        throw new InvalidOperationException("The round profile of SplineExtrude could not be set in this version of the Splines package.");
                    if (profile.GetValue(extrude)?.GetType() != circle) profile.SetValue(extrude, Activator.CreateInstance(circle));
                }
                SetExtrude("Radius", width * 0.5f);
                SetExtrude("SegmentsPerUnit", segments / length);
                _splineExtrudeType.GetMethod("Rebuild").Invoke(extrude, null);
                EditorUtility.SetDirty(extrude);
            }
            else
            {
                var mesh = GenerateMeshAlongSpline((Component)container, shape, width, segments);

                // It would overwrite this mesh with a tube at the next change of the spline.
                var old = _splineExtrudeType != null ? go.GetComponent(_splineExtrudeType) : null;
                if (old != null)
                {
                    Undo.DestroyObjectImmediate(old);
                    removed = "SplineExtrude";
                }

                var mf = go.GetComponent<MeshFilter>();
                if (mf == null) mf = Undo.AddComponent<MeshFilter>(go);
                RecordUndo(mf, "Extrude Spline Mesh");
                mf.sharedMesh = mesh;
            }

            var renderer = go.GetComponent<MeshRenderer>();
            if (renderer == null) renderer = Undo.AddComponent<MeshRenderer>(go);
            RecordUndo(renderer, "Extrude Spline Mesh");
            if (material != null) renderer.sharedMaterial = material;
            else if (renderer.sharedMaterial == null)
            {
                var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                renderer.sharedMaterial = pipeline != null ? pipeline.defaultMaterial : AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
            }

            EditorUtility.SetDirty(go);
            var made = go.GetComponent<MeshFilter>();
            int vertexCount = made != null && made.sharedMesh != null ? made.sharedMesh.vertexCount : 0;
            if (vertexCount == 0)
                throw new InvalidOperationException($"The mesh on {go.name} came out empty. Check that the spline has at least 2 knots at different places.");

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "vertexCount", vertexCount },
                { "removedComponent", removed },
                { "shape", shape },
                { "width", width },
                { "segments", segments },
                { "usedSplineExtrude", usedSplineExtrude },
                { "message", $"Mesh extruded along spline on {go.name}" }
            };
        }

        private static object GetSplineFromContainer(object container)
        {
            var splineProp = _splineContainerType.GetProperty("Spline");
            var spline = splineProp?.GetValue(container);
            if (spline != null) return spline;

            var splinesProp = _splineContainerType.GetProperty("Splines");
            if (splinesProp != null)
            {
                var splines = splinesProp.GetValue(container);
                var countProp = splines.GetType().GetProperty("Count");
                if (countProp != null && (int)countProp.GetValue(splines) > 0)
                {
                    var indexer = splines.GetType().GetProperty("Item");
                    return indexer?.GetValue(splines, new object[] { 0 });
                }
            }

            throw new InvalidOperationException("Failed to get Spline from SplineContainer");
        }

        private static Mesh GenerateMeshAlongSpline(Component container, string shape, float width, int segments)
        {
            var mesh = new Mesh();
            mesh.name = "SplineExtrudedMesh";

            // Points on the curve itself, not on straight lines between the knots.
            var evaluate = _splineContainerType.GetMethod("EvaluatePosition", new[] { typeof(float) })
                ?? throw new MissingMethodException("SplineContainer", "EvaluatePosition");
            var sampledPoints = new List<Vector3>();
            for (int i = 0; i <= segments; i++)
            {
                object at = evaluate.Invoke(container, new object[] { (float)i / segments });
                sampledPoints.Add(container.transform.InverseTransformPoint(new Vector3(
                    Convert.ToSingle(Member.Get(at, "x")), Convert.ToSingle(Member.Get(at, "y")), Convert.ToSingle(Member.Get(at, "z")))));
            }
            float length = 0;
            for (int i = 0; i < segments; i++) length += (sampledPoints[i + 1] - sampledPoints[i]).magnitude;
            bool closed = (bool)Member.Get(GetSplineFromContainer(container), "Closed");
            if (closed && segments < 3)
                throw new ArgumentException("A closed spline needs segments: 3 or more. Nothing was made.");
            if (length <= 0)
                throw new ArgumentException("The spline has no length, or every sampled point falls on the same place (then use another number of segments). Nothing was made.");

            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            var uvs = new List<Vector2>();

            int crossSectionVerts;

            crossSectionVerts = shape == "rail" ? 4 : 2;

            float halfWidth = width * 0.5f;

            for (int i = 0; i < sampledPoints.Count; i++)
            {
                Vector3 point = sampledPoints[i];
                // The direction between the neighbours, so that the pieces meet without a step.
                int last = sampledPoints.Count - 1;
                Vector3 forward = (sampledPoints[i < last ? i + 1 : closed ? 1 : last] - sampledPoints[i > 0 ? i - 1 : closed ? last - 1 : 0]).normalized;

                if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;

                Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
                if (right.sqrMagnitude < 0.001f)
                    right = Vector3.Cross(Vector3.right, forward).normalized;
                Vector3 up = Vector3.Cross(forward, right).normalized;

                float vCoord = (float)i / (sampledPoints.Count - 1);

                if (shape == "rail")
                {
                    vertices.Add(point - right * halfWidth);
                    vertices.Add(point - right * halfWidth + up * width);
                    vertices.Add(point + right * halfWidth + up * width);
                    vertices.Add(point + right * halfWidth);
                    uvs.Add(new Vector2(0, vCoord));
                    uvs.Add(new Vector2(0.33f, vCoord));
                    uvs.Add(new Vector2(0.66f, vCoord));
                    uvs.Add(new Vector2(1, vCoord));
                }
                else // flat
                {
                    vertices.Add(point - right * halfWidth);
                    vertices.Add(point + right * halfWidth);
                    uvs.Add(new Vector2(0, vCoord));
                    uvs.Add(new Vector2(1, vCoord));
                }
            }

            // Build triangles
            for (int i = 0; i < sampledPoints.Count - 1; i++)
            {
                for (int j = 0; j < crossSectionVerts; j++)
                {
                    int current = i * crossSectionVerts + j;
                    int next = i * crossSectionVerts + (j + 1) % crossSectionVerts;
                    int currentNext = (i + 1) * crossSectionVerts + j;
                    int nextNext = (i + 1) * crossSectionVerts + (j + 1) % crossSectionVerts;

                    // Only connect left-right, not wrap around
                    if (j >= crossSectionVerts - 1) continue;

                    triangles.Add(current);
                    triangles.Add(currentNext);
                    triangles.Add(next);

                    triangles.Add(next);
                    triangles.Add(currentNext);
                    triangles.Add(nextNext);
                }
            }

            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.SetUVs(0, uvs);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            return mesh;
        }
    }
}

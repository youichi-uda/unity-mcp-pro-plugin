using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class PhysicsCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("add_collider", AddCollider);
            router.Register("setup_rigidbody", SetupRigidbody);
            router.Register("get_physics_layers", GetPhysicsLayers);
            router.Register("set_collision_matrix", SetCollisionMatrix);
            router.Register("raycast_test", RaycastTest);
            router.Register("add_joint", AddJoint);
        }

        private static object AddCollider(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string type = GetStringParam(p, "type", "Box");
            bool isTrigger = GetBoolParam(p, "is_trigger");
            string sizeStr = GetStringParam(p, "size");
            string centerStr = GetStringParam(p, "center");
            float radius = GetFloatParam(p, "radius", -1f);

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var existing = go.GetComponents<Collider>();
            Collider collider;

            switch (type.ToLower())
            {
                case "box":
                    var box = Undo.AddComponent<BoxCollider>(go);
                    if (!string.IsNullOrEmpty(sizeStr)) box.size = TypeParser.ParseVector3(sizeStr);
                    if (!string.IsNullOrEmpty(centerStr)) box.center = TypeParser.ParseVector3(centerStr);
                    collider = box;
                    break;
                case "sphere":
                    var sphere = Undo.AddComponent<SphereCollider>(go);
                    if (radius >= 0) sphere.radius = radius;
                    if (!string.IsNullOrEmpty(centerStr)) sphere.center = TypeParser.ParseVector3(centerStr);
                    collider = sphere;
                    break;
                case "capsule":
                    var capsule = Undo.AddComponent<CapsuleCollider>(go);
                    if (radius >= 0) capsule.radius = radius;
                    if (!string.IsNullOrEmpty(centerStr)) capsule.center = TypeParser.ParseVector3(centerStr);
                    collider = capsule;
                    break;
                case "mesh":
                    var meshCollider = Undo.AddComponent<MeshCollider>(go);
                    // Unity supports only convex ones as triggers.
                    if (isTrigger) meshCollider.convex = true;
                    collider = meshCollider;
                    break;
                default:
                    throw new ArgumentException($"Unknown collider type: {type}. Use Box, Sphere, Capsule or Mesh.");
            }

            collider.isTrigger = isTrigger;

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "colliderType", collider.GetType().Name },
                { "isTrigger", collider.isTrigger }
            };
            var warnings = new List<string>();
            var ignored = new List<object>();
            if (!string.IsNullOrEmpty(sizeStr) && !(collider is BoxCollider)) ignored.Add("size");
            if (radius >= 0 && !(collider is SphereCollider || collider is CapsuleCollider)) ignored.Add("radius");
            if (!string.IsNullOrEmpty(centerStr) && collider is MeshCollider) ignored.Add("center");
            if (ignored.Count > 0)
            {
                result["ignored"] = ignored;
                warnings.Add($"A {collider.GetType().Name} has no {string.Join(", ", ignored)}, so that was not used.");
            }
            if (collider is MeshCollider && isTrigger)
                warnings.Add("The collider was made convex, because Unity has no other mesh triggers: hollows and holes are filled.");
            if (existing.Length > 0)
            {
                result["existingColliders"] = existing.Select(c => (object)(c.GetType().Name + (c.isTrigger ? " (trigger)" : ""))).ToList();
                string solid = string.Join(", ", existing.Where(c => !c.isTrigger && c.enabled).Select(c => c.GetType().Name));
                if (isTrigger && solid != "")
                    warnings.Add($"{go.name} still has a solid collider ({solid}), so other objects can't pass through it. " +
                        "To have only a trigger, undo this and set isTrigger on that one with update_component.");
            }
            if (warnings.Count > 0) result["warning"] = string.Join(" ", warnings);
            return result;
        }

        private static object SetupRigidbody(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var rb = go.GetComponent<Rigidbody>();
            if (rb == null)
                rb = Undo.AddComponent<Rigidbody>(go);
            else
                RecordUndo(rb, "Setup Rigidbody");

            if (p.ContainsKey("mass")) rb.mass = GetFloatParam(p, "mass", 1f);
            if (p.ContainsKey("use_gravity")) rb.useGravity = GetBoolParam(p, "use_gravity", true);
            if (p.ContainsKey("is_kinematic")) rb.isKinematic = GetBoolParam(p, "is_kinematic");
#if UNITY_6000_0_OR_NEWER
            if (p.ContainsKey("drag")) rb.linearDamping = GetFloatParam(p, "drag");
            if (p.ContainsKey("angular_drag")) rb.angularDamping = GetFloatParam(p, "angular_drag", 0.05f);
#else
            if (p.ContainsKey("drag")) rb.drag = GetFloatParam(p, "drag");
            if (p.ContainsKey("angular_drag")) rb.angularDrag = GetFloatParam(p, "angular_drag", 0.05f);
#endif

            string constraintsStr = GetStringParam(p, "constraints");
            if (!string.IsNullOrEmpty(constraintsStr))
            {
                RigidbodyConstraints constraints = RigidbodyConstraints.None;
                foreach (var c in constraintsStr.Split(','))
                {
                    if (string.IsNullOrWhiteSpace(c)) continue;
                    // A sum such as 80 is fine, but not a bit that stands for nothing.
                    if (!Enum.TryParse<RigidbodyConstraints>(c.Trim(), true, out var parsed) || (parsed & ~RigidbodyConstraints.FreezeAll) != 0)
                        throw new ArgumentException($"Unknown constraint: {c.Trim()}. Use {string.Join(", ", Enum.GetNames(typeof(RigidbodyConstraints)))}. Nothing was changed.");
                    constraints |= parsed;
                }
                rb.constraints = constraints;
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "mass", rb.mass },
                { "useGravity", rb.useGravity },
                { "isKinematic", rb.isKinematic },
                { "constraints", ConstraintNames(rb.constraints) }
            };
        }

        /// <summary>Unity's enum has no [Flags], so its own ToString gives a number for more than one.</summary>
        private static string ConstraintNames(RigidbodyConstraints value)
        {
            if (Enum.IsDefined(typeof(RigidbodyConstraints), value)) return value.ToString();
            return string.Join(", ", new[]
            {
                RigidbodyConstraints.FreezePositionX, RigidbodyConstraints.FreezePositionY, RigidbodyConstraints.FreezePositionZ,
                RigidbodyConstraints.FreezeRotationX, RigidbodyConstraints.FreezeRotationY, RigidbodyConstraints.FreezeRotationZ
            }.Where(c => (value & c) != 0));
        }

        private static object GetPhysicsLayers(Dictionary<string, object> p)
        {
            var layers = new List<object>();
            for (int i = 0; i < 32; i++)
            {
                string name = LayerMask.LayerToName(i);
                if (!string.IsNullOrEmpty(name))
                {
                    layers.Add(new Dictionary<string, object>
                    {
                        { "index", i },
                        { "name", name }
                    });
                }
            }

            var collisionMatrix = new List<object>();
            var collisionMatrix2D = new List<object>();
            for (int i = 0; i < 32; i++)
            {
                string nameA = LayerMask.LayerToName(i);
                if (string.IsNullOrEmpty(nameA)) continue;
                for (int j = i; j < 32; j++)
                {
                    string nameB = LayerMask.LayerToName(j);
                    if (string.IsNullOrEmpty(nameB)) continue;
                    void AddTo(List<object> matrix) => matrix.Add(new Dictionary<string, object>
                    {
                        { "layerA", nameA },
                        { "layerB", nameB },
                        { "ignored", true }
                    });
                    if (Physics.GetIgnoreLayerCollision(i, j)) AddTo(collisionMatrix);
                    if (Physics2D.GetIgnoreLayerCollision(i, j)) AddTo(collisionMatrix2D);
                }
            }

            return new Dictionary<string, object>
            {
                { "layers", layers },
                { "ignoredCollisions", collisionMatrix },
                { "ignoredCollisions2D", collisionMatrix2D }
            };
        }

        /// <summary>3D and 2D physics are two separate worlds in Unity, each with its own colliders and layer matrix.</summary>
        private static bool Is2D(Dictionary<string, object> p)
        {
            string physics = GetStringParam(p, "physics", "3D");
            switch (physics.ToLowerInvariant())
            {
                case "3d": return false;
                case "2d": return true;
                default: throw new ArgumentException($"physics must be 3D or 2D, not {physics}");
            }
        }

        private static object SetCollisionMatrix(Dictionary<string, object> p)
        {
            string layerA = GetStringParam(p, "layer_a");
            string layerB = GetStringParam(p, "layer_b");
            bool collide = GetBoolParam(p, "collide", true);
            bool flat = Is2D(p);

            if (string.IsNullOrEmpty(layerA) || string.IsNullOrEmpty(layerB))
                throw new ArgumentException("layer_a and layer_b are required");

            int idxA = LayerMask.NameToLayer(layerA);
            int idxB = LayerMask.NameToLayer(layerB);
            if (idxA < 0) throw new ArgumentException($"Layer not found: {layerA}");
            if (idxB < 0) throw new ArgumentException($"Layer not found: {layerB}");

            if (flat) Physics2D.IgnoreLayerCollision(idxA, idxB, !collide);
            else Physics.IgnoreLayerCollision(idxA, idxB, !collide);
            return Success($"Set collision between '{layerA}' and '{layerB}' to {(collide ? "enabled" : "disabled")} " +
                (flat ? "in 2D physics" : "in 3D physics. 2D colliders have a matrix of their own: pass physics: \"2D\" for them."));
        }

        private static object RaycastTest(Dictionary<string, object> p)
        {
            string originStr = GetStringParam(p, "origin", "0,0,0");
            string directionStr = GetStringParam(p, "direction", "0,-1,0");
            float maxDistance = GetFloatParam(p, "max_distance", 1000f);
            int layerMask = GetIntParam(p, "layer_mask", -1);

            var origin = TypeParser.ParseVector3(originStr);
            var direction = TypeParser.ParseVector3(directionStr);
            if (Is2D(p)) return RaycastTest2D(origin, direction, maxDistance, layerMask);

            // Objects that were moved since the last physics step are still at their old place without this.
            Physics.SyncTransforms();
            if (Physics.Raycast(origin, direction.normalized, out RaycastHit hit, maxDistance, layerMask))
            {
                return new Dictionary<string, object>
                {
                    { "hit", true },
                    { "gameObject", hit.collider.gameObject.name },
                    { "point", $"Vector3({hit.point.x},{hit.point.y},{hit.point.z})" },
                    { "normal", $"Vector3({hit.normal.x},{hit.normal.y},{hit.normal.z})" },
                    { "distance", hit.distance },
                    { "collider", hit.collider.GetType().Name }
                };
            }

            var miss = new Dictionary<string, object> { { "hit", false } };
            var found = RaycastTest2D(origin, direction, maxDistance, layerMask);
            if ((bool)found["hit"])
                miss["warning"] = $"Only 3D colliders were tested, but there is a 2D one on this line, on {found["gameObject"]}. Pass physics: \"2D\" to test those.";
            return miss;
        }

        private static Dictionary<string, object> RaycastTest2D(Vector3 origin, Vector3 direction, float maxDistance, int layerMask)
        {
            Physics2D.SyncTransforms();
            var hit = ((Vector2)direction).sqrMagnitude > 0
                ? Physics2D.Raycast(origin, ((Vector2)direction).normalized, maxDistance, layerMask) : default;
            if (hit.collider == null) return new Dictionary<string, object> { { "hit", false } };
            return new Dictionary<string, object>
            {
                { "hit", true },
                { "gameObject", hit.collider.gameObject.name },
                { "point", $"Vector2({hit.point.x},{hit.point.y})" },
                { "normal", $"Vector2({hit.normal.x},{hit.normal.y})" },
                { "distance", hit.distance },
                { "collider", hit.collider.GetType().Name }
            };
        }

        private static object AddJoint(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string type = GetStringParam(p, "type", "Fixed");
            string connectedPath = GetStringParam(p, "connected_body");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            Joint joint;

            switch (type.ToLower())
            {
                case "hinge": joint = Undo.AddComponent<HingeJoint>(go); break;
                case "spring": joint = Undo.AddComponent<SpringJoint>(go); break;
                case "fixed": joint = Undo.AddComponent<FixedJoint>(go); break;
                case "character": joint = Undo.AddComponent<CharacterJoint>(go); break;
                case "configurable": joint = Undo.AddComponent<ConfigurableJoint>(go); break;
                default: throw new ArgumentException($"Unknown joint type: {type}");
            }

            if (!string.IsNullOrEmpty(connectedPath))
            {
                var connected = FindGameObject(connectedPath);
                var connectedRb = connected.GetComponent<Rigidbody>();
                if (connectedRb == null) connectedRb = Undo.AddComponent<Rigidbody>(connected);
                joint.connectedBody = connectedRb;
            }

            if (go.GetComponent<Rigidbody>() == null)
                Undo.AddComponent<Rigidbody>(go);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "jointType", joint.GetType().Name }
            };
            PropertySetter.SetAll(new[] { joint }, GetDictParam(p, "properties"), result);
            result["connectedBody"] = joint.connectedBody != null ? joint.connectedBody.name : "none";
            return result;
        }
    }
}

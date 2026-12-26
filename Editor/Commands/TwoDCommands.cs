using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEditor.U2D;
using UnityEngine.U2D;

namespace UnityMcpPro
{
    public class TwoDCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_sprite_renderer", CreateSpriteRenderer);
            router.Register("create_tilemap", CreateTilemap);
            router.Register("set_tilemap_tile", SetTilemapTile);
            router.Register("create_sprite_atlas", CreateSpriteAtlas);
            router.Register("add_2d_collider", Add2DCollider);
            router.Register("setup_2d_physics", Setup2DPhysics);
        }

        private static object CreateSpriteRenderer(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_sprite_renderer");

            string spritePath = GetStringParam(p, "sprite_path");
            if (string.IsNullOrEmpty(spritePath))
                throw new ArgumentException("sprite_path is required");

            string name = GetStringParam(p, "name");
            string posStr = GetStringParam(p, "position");
            string sortingLayer = GetStringParam(p, "sorting_layer");
            int orderInLayer = GetIntParam(p, "order_in_layer", 0);
            string colorStr = GetStringParam(p, "color");

            // Load the sprite from asset path
            Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(spritePath);
            if (sprite == null)
            {
                // If the asset is a Texture2D, try to get the sprite sub-asset
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(spritePath);
                if (texture != null)
                {
                    var allAssets = AssetDatabase.LoadAllAssetsAtPath(spritePath);
                    foreach (var asset in allAssets)
                    {
                        if (asset is Sprite s)
                        {
                            sprite = s;
                            break;
                        }
                    }

                    if (sprite == null)
                        throw new ArgumentException(
                            $"Texture at '{spritePath}' has no Sprite sub-asset. Set Texture Type to 'Sprite (2D and UI)' in the import settings.");
                }
                else
                {
                    throw new ArgumentException($"No Sprite or Texture2D found at '{spritePath}'");
                }
            }

            // Derive name from sprite if not provided
            if (string.IsNullOrEmpty(name))
                name = sprite.name;

            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Create Sprite Renderer");

            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;

            if (!string.IsNullOrEmpty(posStr))
                go.transform.position = TypeParser.ParseVector3(posStr);

            if (!string.IsNullOrEmpty(sortingLayer))
                sr.sortingLayerName = sortingLayer;

            sr.sortingOrder = orderInLayer;

            if (!string.IsNullOrEmpty(colorStr))
                sr.color = TypeParser.ParseColor(colorStr);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "path", GetGameObjectPath(go) },
                { "sprite", sprite.name },
                { "sortingLayer", sr.sortingLayerName },
                { "orderInLayer", sr.sortingOrder }
            };
        }

        private static object CreateTilemap(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_tilemap");

            string name = GetStringParam(p, "name", "Tilemap");
            string cellSizeStr = GetStringParam(p, "cell_size", "1,1,0");
            int sortingOrder = GetIntParam(p, "sorting_order", 0);
            string tileAnchorStr = GetStringParam(p, "tile_anchor");

            // Create Grid parent
            var gridGo = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(gridGo, "Create Tilemap");
            var grid = gridGo.AddComponent<Grid>();
            grid.cellSize = TypeParser.ParseVector3(cellSizeStr);

            // Create Tilemap child
            var tilemapGo = new GameObject("Tilemap");
            tilemapGo.transform.SetParent(gridGo.transform, false);
            Undo.RegisterCreatedObjectUndo(tilemapGo, "Create Tilemap Child");

            var tilemap = tilemapGo.AddComponent<Tilemap>();
            var renderer = tilemapGo.AddComponent<TilemapRenderer>();
            tilemapGo.AddComponent<TilemapCollider2D>();

            renderer.sortingOrder = sortingOrder;

            if (!string.IsNullOrEmpty(tileAnchorStr))
                tilemap.tileAnchor = TypeParser.ParseVector3(tileAnchorStr);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gridObject", gridGo.name },
                { "gridPath", GetGameObjectPath(gridGo) },
                { "tilemapPath", GetGameObjectPath(tilemapGo) },
                { "cellSize", cellSizeStr },
                { "sortingOrder", sortingOrder }
            };
        }

        private static object SetTilemapTile(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_tilemap_tile");

            string targetPath = GetStringParam(p, "target");
            string tilePath = GetStringParam(p, "tile_path");
            string posStr = GetStringParam(p, "position");
            string mode = GetStringParam(p, "mode", "place");
            string endPosStr = GetStringParam(p, "end_position");

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(posStr))
                throw new ArgumentException("position is required");

            var go = FindGameObject(targetPath);
            var tilemap = go.GetComponent<Tilemap>();
            if (tilemap == null)
                throw new ArgumentException($"No Tilemap component found on '{targetPath}'");

            RecordUndo(tilemap, "Set Tilemap Tile");

            // Parse position (x,y)
            var posParts = posStr.Split(',');
            if (posParts.Length < 2)
                throw new ArgumentException("position must be 'x,y' integer coordinates");
            var pos = new Vector3Int(int.Parse(posParts[0].Trim()), int.Parse(posParts[1].Trim()), 0);

            switch (mode.ToLower())
            {
                case "place":
                {
                    if (string.IsNullOrEmpty(tilePath))
                        throw new ArgumentException("tile_path is required for place mode");

                    var tile = AssetDatabase.LoadAssetAtPath<TileBase>(tilePath);
                    if (tile == null)
                        throw new ArgumentException($"No TileBase asset found at '{tilePath}'");

                    tilemap.SetTile(pos, tile);

                    return new Dictionary<string, object>
                    {
                        { "success", true },
                        { "mode", "place" },
                        { "position", posStr },
                        { "tile", tile.name }
                    };
                }

                case "remove":
                {
                    tilemap.SetTile(pos, null);

                    return new Dictionary<string, object>
                    {
                        { "success", true },
                        { "mode", "remove" },
                        { "position", posStr }
                    };
                }

                case "box":
                {
                    if (string.IsNullOrEmpty(tilePath))
                        throw new ArgumentException("tile_path is required for box mode");
                    if (string.IsNullOrEmpty(endPosStr))
                        throw new ArgumentException("end_position is required for box mode");

                    var tile = AssetDatabase.LoadAssetAtPath<TileBase>(tilePath);
                    if (tile == null)
                        throw new ArgumentException($"No TileBase asset found at '{tilePath}'");

                    var endParts = endPosStr.Split(',');
                    if (endParts.Length < 2)
                        throw new ArgumentException("end_position must be 'x,y' integer coordinates");
                    var endPos = new Vector3Int(int.Parse(endParts[0].Trim()), int.Parse(endParts[1].Trim()), 0);

                    // Fill the rectangular region
                    int minX = Mathf.Min(pos.x, endPos.x);
                    int maxX = Mathf.Max(pos.x, endPos.x);
                    int minY = Mathf.Min(pos.y, endPos.y);
                    int maxY = Mathf.Max(pos.y, endPos.y);
                    int count = 0;

                    for (int x = minX; x <= maxX; x++)
                    {
                        for (int y = minY; y <= maxY; y++)
                        {
                            tilemap.SetTile(new Vector3Int(x, y, 0), tile);
                            count++;
                        }
                    }

                    return new Dictionary<string, object>
                    {
                        { "success", true },
                        { "mode", "box" },
                        { "from", posStr },
                        { "to", endPosStr },
                        { "tilesPlaced", count },
                        { "tile", tile.name }
                    };
                }

                default:
                    throw new ArgumentException($"Unknown mode: {mode}. Use 'place', 'remove', or 'box'.");
            }
        }

        private static object CreateSpriteAtlas(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_sprite_atlas");

            string path = GetStringParam(p, "path");
            string[] sources = GetStringListParam(p, "sources");
            bool includeInBuild = GetBoolParam(p, "include_in_build", true);

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");
            if (sources == null || sources.Length == 0)
                throw new ArgumentException("sources array is required and must not be empty");

            if (!path.EndsWith(".spriteatlas"))
                path += ".spriteatlas";
            RefuseOverwrite(p, path);

            // Create the SpriteAtlas asset
            var atlas = new SpriteAtlas();

            // Configure packing settings
            var packingSettings = new SpriteAtlasPackingSettings
            {
                enableRotation = false,
                enableTightPacking = true,
                padding = 4
            };
            atlas.SetPackingSettings(packingSettings);

            // Configure texture settings
            var textureSettings = new SpriteAtlasTextureSettings
            {
                readable = false,
                generateMipMaps = false,
                filterMode = FilterMode.Bilinear,
                sRGB = true
            };
            atlas.SetTextureSettings(textureSettings);

            atlas.SetIncludeInBuild(includeInBuild);

            // Add source objects (folders or sprites)
            var packables = new List<UnityEngine.Object>();
            var notFound = new List<object>();
            foreach (var source in sources)
            {
                var obj = AssetDatabase.LoadMainAssetAtPath(source);
                if (obj != null)
                    packables.Add(obj);
                else
                    notFound.Add(source);
            }
            if (packables.Count == 0 && notFound.Count > 0)
                throw new ArgumentException($"None of the sources exist: {string.Join(", ", notFound)}. Pass folders or sprites as asset paths, such as Assets/Sprites. Nothing was created.");

            if (packables.Count > 0)
#pragma warning disable CS0618 // SpriteAtlas V1 is obsolete in Unity 7, still functional
                atlas.Add(packables.ToArray());
#pragma warning restore CS0618

            // Ensure directory exists
            string dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !AssetDatabase.IsValidFolder(dir))
            {
                string[] folders = dir.Replace("\\", "/").Split('/');
                string currentPath = folders[0];
                for (int i = 1; i < folders.Length; i++)
                {
                    string nextPath = currentPath + "/" + folders[i];
                    if (!AssetDatabase.IsValidFolder(nextPath))
                        AssetDatabase.CreateFolder(currentPath, folders[i]);
                    currentPath = nextPath;
                }
            }

            AssetDatabase.CreateAsset(atlas, path);
            AssetDatabase.SaveAssets();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "sourcesAdded", packables.Count },
                { "includeInBuild", includeInBuild }
            };
            if (notFound.Count > 0)
            {
                result["notFound"] = notFound;
                result["warning"] = $"These sources do not exist and are not in the atlas: {string.Join(", ", notFound)}.";
            }
            return result;
        }

        private static object Add2DCollider(Dictionary<string, object> p)
        {
            string targetPath = GetStringParam(p, "target");
            string type = GetStringParam(p, "type");
            string bodyNote = null;
            bool isTrigger = GetBoolParam(p, "is_trigger");
            string sizeStr = GetStringParam(p, "size");
            float radius = GetFloatParam(p, "radius", -1f);
            bool usedByComposite = GetBoolParam(p, "used_by_composite");

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(type))
                throw new ArgumentException("type is required");

            var go = FindGameObject(targetPath);
            Collider2D collider;

            switch (type.ToLower())
            {
                case "box2d":
                    var box = Undo.AddComponent<BoxCollider2D>(go);
                    if (!string.IsNullOrEmpty(sizeStr))
                        box.size = TypeParser.ParseVector2(sizeStr);
                    collider = box;
                    break;

                case "circle2d":
                    var circle = Undo.AddComponent<CircleCollider2D>(go);
                    if (radius >= 0) circle.radius = radius;
                    collider = circle;
                    break;

                case "polygon2d":
                    collider = Undo.AddComponent<PolygonCollider2D>(go);
                    break;

                case "edge2d":
                    collider = Undo.AddComponent<EdgeCollider2D>(go);
                    break;

                case "capsule2d":
                    var capsule = Undo.AddComponent<CapsuleCollider2D>(go);
                    if (!string.IsNullOrEmpty(sizeStr))
                        capsule.size = TypeParser.ParseVector2(sizeStr);
                    collider = capsule;
                    break;

                case "composite2d":
                    // Unity adds a Rigidbody2D with it, and a new one falls. A tilemap is ground.
                    bool hadBody = go.GetComponent<Rigidbody2D>() != null;
                    collider = Undo.AddComponent<CompositeCollider2D>(go);
                    var body = go.GetComponent<Rigidbody2D>();
                    if (!hadBody && body != null)
                    {
                        if (go.GetComponent<UnityEngine.Tilemaps.Tilemap>() != null) body.bodyType = RigidbodyType2D.Static;
                        bodyNote = $"added ({body.bodyType})";
                    }
                    break;

                default:
                    throw new ArgumentException(
                        $"Unknown 2D collider type: {type}. Use: Box2D, Circle2D, Polygon2D, Edge2D, Capsule2D, Composite2D");
            }

            collider.isTrigger = isTrigger;

            if (usedByComposite)
            {
#if UNITY_6000_0_OR_NEWER
                collider.compositeOperation = Collider2D.CompositeOperation.Merge;
#else
                collider.usedByComposite = true;
#endif
            }

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "colliderType", collider.GetType().Name },
                { "isTrigger", isTrigger },
#if UNITY_6000_0_OR_NEWER
                { "usedByComposite", collider.compositeOperation != Collider2D.CompositeOperation.None }
#else
                { "usedByComposite", collider.usedByComposite }
#endif
            };
            var warnings = new List<string>();
            var ignored = new List<object>();
            if (!string.IsNullOrEmpty(sizeStr) && !(collider is BoxCollider2D || collider is CapsuleCollider2D)) ignored.Add("size");
            if (radius >= 0 && !(collider is CircleCollider2D)) ignored.Add("radius");
            if (ignored.Count > 0)
            {
                result["ignored"] = ignored;
                warnings.Add($"{string.Join(" and ", ignored)} was not used: a {collider.GetType().Name} has no such setting here.");
            }
            if (bodyNote != null)
            {
                result["rigidbody2D"] = bodyNote;
                if (bodyNote.Contains("Dynamic"))
                    warnings.Add("Unity added a Rigidbody2D with this collider, so the object falls in Play Mode. For ground, use setup_2d_physics with body_type Static.");
            }
            if (collider is CompositeCollider2D && !go.GetComponentsInChildren<Collider2D>(true).Any(c => IsMerged(c) && BodyObject(c) == go))
                warnings.Add("A CompositeCollider2D has no shape of its own, and no other collider on this object or below it is part of it yet. " +
                    "For one that is already there, set its " +
#if UNITY_6000_0_OR_NEWER
                    "compositeOperation to Merge" +
#else
                    "usedByComposite to true" +
#endif
                    " with update_component; for a new one, pass used_by_composite.");
            if (warnings.Count > 0) result["warning"] = string.Join(" ", warnings);
            return result;
        }

        /// <summary>The object whose Rigidbody2D a collider belongs to. attachedRigidbody is null for an inactive one.</summary>
        private static GameObject BodyObject(Collider2D collider)
        {
            var body = collider.gameObject.GetComponentInParent<Rigidbody2D>(true);
            return body != null ? body.gameObject : null;
        }

        private static bool IsMerged(Collider2D collider)
        {
#if UNITY_6000_0_OR_NEWER
            return collider.compositeOperation != Collider2D.CompositeOperation.None;
#else
            return collider.usedByComposite;
#endif
        }

        private static object Setup2DPhysics(Dictionary<string, object> p)
        {
            string targetPath = GetStringParam(p, "target");
            string bodyTypeStr = GetStringParam(p, "body_type");
            string collisionDetectionStr = GetStringParam(p, "collision_detection");

            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");

            // Read the names before touching the object, so a wrong one changes nothing.
            RigidbodyType2D? bodyType = null;
            switch (bodyTypeStr?.ToLowerInvariant())
            {
                case null: break;
                case "dynamic": bodyType = RigidbodyType2D.Dynamic; break;
                case "kinematic": bodyType = RigidbodyType2D.Kinematic; break;
                case "static": bodyType = RigidbodyType2D.Static; break;
                default:
                    throw new ArgumentException($"Unknown body type: {bodyTypeStr}. Use: Dynamic, Kinematic, Static");
            }
            CollisionDetectionMode2D? detection = null;
            switch (collisionDetectionStr?.ToLowerInvariant())
            {
                case null: break;
                case "discrete": detection = CollisionDetectionMode2D.Discrete; break;
                case "continuous": detection = CollisionDetectionMode2D.Continuous; break;
                default:
                    throw new ArgumentException(
                        $"Unknown collision detection mode: {collisionDetectionStr}. Use: Discrete, Continuous");
            }

            var go = FindGameObject(targetPath);
            var rb = go.GetComponent<Rigidbody2D>();
            bool added = rb == null;
            if (added)
            {
                rb = Undo.AddComponent<Rigidbody2D>(go);
                if (rb == null)
                    throw new InvalidOperationException($"Unity refused to add a Rigidbody2D to {go.name} (see the console)");
            }
            else
                RecordUndo(rb, "Setup 2D Physics");

            // A body that was already there keeps every setting the call leaves out. The defaults
            // are for a new one.
            bool Has(string key) => added || (p.TryGetValue(key, out var v) && v != null);

            if (bodyType.HasValue) rb.bodyType = bodyType.Value;
            if (Has("gravity_scale")) rb.gravityScale = GetFloatParam(p, "gravity_scale", 1f);
            if (Has("mass")) rb.mass = GetFloatParam(p, "mass", 1f);
#if UNITY_6000_0_OR_NEWER
            if (Has("linear_drag")) rb.linearDamping = GetFloatParam(p, "linear_drag", 0f);
            if (Has("angular_drag")) rb.angularDamping = GetFloatParam(p, "angular_drag", 0.05f);
#else
            if (Has("linear_drag")) rb.drag = GetFloatParam(p, "linear_drag", 0f);
            if (Has("angular_drag")) rb.angularDrag = GetFloatParam(p, "angular_drag", 0.05f);
#endif
            // Only the rotation: a frozen X or Y position stays frozen.
            if (Has("freeze_rotation"))
                rb.constraints = GetBoolParam(p, "freeze_rotation")
                    ? rb.constraints | RigidbodyConstraints2D.FreezeRotation
                    : rb.constraints & ~RigidbodyConstraints2D.FreezeRotation;
            if (detection.HasValue) rb.collisionDetectionMode = detection.Value;

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "added", added },
                { "bodyType", rb.bodyType.ToString() },
                { "mass", rb.mass },
                { "gravityScale", rb.gravityScale },
                { "freezeRotation", (rb.constraints & RigidbodyConstraints2D.FreezeRotation) != 0 },
                { "collisionDetection", rb.collisionDetectionMode.ToString() }
            };
        }
    }
}

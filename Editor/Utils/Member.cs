using System;
using System.Globalization;
using System.Reflection;

namespace UnityMcpPro
{
    /// <summary>
    /// Reads and writes members of package types that are only known at run time. A member can be
    /// a field in one package version and a property in another. Nothing is skipped: a name that
    /// isn't there throws.
    /// </summary>
    public static class Member
    {
        private const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;

        /// <summary>`path` may go through structs: "TrackerSettings.PositionDamping".</summary>
        public static void Set(object target, string path, object value)
        {
            int dot = path.IndexOf('.');
            if (dot < 0) { SetOne(target, path, value); return; }

            string name = path.Substring(0, dot);
            object inner = Get(target, name) ?? throw new InvalidOperationException($"{target.GetType().Name}.{name} is null");
            Set(inner, path.Substring(dot + 1), value);
            // A struct was changed in a copy.
            if (inner.GetType().IsValueType) SetOne(target, name, inner);
        }

        public static object Get(object target, string path)
        {
            foreach (string name in path.Split('.'))
            {
                if (target == null) throw new InvalidOperationException($"Can't read {path}: a part of it is null");
                var type = target.GetType();
                var property = type.GetProperty(name, PublicInstance);
                if (property != null && property.CanRead) { target = property.GetValue(target); continue; }
                var field = type.GetField(name, PublicInstance) ?? throw new MissingMemberException(type.Name, name);
                target = field.GetValue(target);
            }
            return target;
        }

        /// <summary>Null when the type has no such member.</summary>
        public static Type TypeOf(Type type, string name)
            => type.GetProperty(name, PublicInstance)?.PropertyType ?? type.GetField(name, PublicInstance)?.FieldType;

        private static void SetOne(object target, string name, object value)
        {
            var type = target.GetType();
            var property = type.GetProperty(name, PublicInstance);
            if (property != null && property.CanWrite) { property.SetValue(target, Fit(value, property.PropertyType)); return; }
            var field = type.GetField(name, PublicInstance) ?? throw new MissingMemberException(type.Name, name);
            field.SetValue(target, Fit(value, field.FieldType));
        }

        private static object Fit(object value, Type type)
            => value is IConvertible && type.IsPrimitive && value.GetType() != type
                ? Convert.ChangeType(value, type, CultureInfo.InvariantCulture)
                : value;
    }
}

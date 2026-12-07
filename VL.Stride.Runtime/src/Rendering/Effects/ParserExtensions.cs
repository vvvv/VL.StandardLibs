using System;
using System.Linq;
using Stride.Core.Mathematics;
using System.Collections.Generic;
using Stride.Shaders.Parsing.SDSL.AST;
using Operator = Stride.Shaders.Core.Operator;

namespace VL.Stride.Rendering
{
    public static class ParserExtensions
    {
        public static bool TryGetAttribute(this MethodOrMember v, string attrName, out AnyShaderAttribute attribute)
        {
            if (v.Attributes is not null)
            {
                foreach (var a in v.Attributes)
                {
                    if (a is AnyShaderAttribute decl && decl.Name == attrName)
                    {
                        attribute = decl;
                        return true;
                    }
                }
            }

            attribute = null;
            return false;
        }

        public static string ParseString(this AnyShaderAttribute attr)
        {
            return attr.Parameters.FirstOrDefault()?.GetStringValue();
        }

        public static List<string> ParseStringList(this AnyShaderAttribute attr)
        {
            return attr.Parameters
                .Select(p => p?.GetStringValue())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();
        }

        public static List<string> ParseStringAsCommaSeparatedList(this AnyShaderAttribute attr)
        {
            return attr.Parameters
                .Select(p => p?.GetStringValue())
                .Where(s => s != null)
                .SelectMany(s => s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct()
                .ToList();
        }

        public static bool ParseBool(this AnyShaderAttribute attr, int index = 0) => attr.Parameters.ElementAtOrDefault(index).GetBoolDefault();

        public static float ParseFloat(this AnyShaderAttribute attr, int index = 0) => attr.Parameters.ElementAtOrDefault(index).GetFloatValue();

        public static int ParseInt(this AnyShaderAttribute attr, int index = 0) => attr.Parameters.ElementAtOrDefault(index).GetIntValue();

        public static Int2 ParseInt2(this AnyShaderAttribute attr) => new Int2(attr.ParseInt(0), attr.ParseInt(1));

        public static Int3 ParseInt3(this AnyShaderAttribute attr) => new Int3(attr.ParseInt(0), attr.ParseInt(1), attr.ParseInt(2));

        public static Int4 ParseInt4(this AnyShaderAttribute attr) => new Int4(attr.ParseInt(0), attr.ParseInt(1), attr.ParseInt(2), attr.ParseInt(3));

        public static object ParseBoxed(this AnyShaderAttribute attr, Type type, object defaultVlaue = null)
        {
            if (type == typeof(float))
                return attr.Parameters.ElementAtOrDefault(0).GetFloatValue();

            if (type == typeof(Vector2))
                return new Vector2(attr.Parameters.ElementAtOrDefault(0).GetFloatValue(), attr.Parameters.ElementAtOrDefault(1).GetFloatValue());

            if (type == typeof(Vector3))
                return new Vector3(attr.Parameters.ElementAtOrDefault(0).GetFloatValue(), attr.Parameters.ElementAtOrDefault(1).GetFloatValue(), attr.Parameters.ElementAtOrDefault(2).GetFloatValue());

            if (type == typeof(Vector4))
                return new Vector4(attr.Parameters.ElementAtOrDefault(0).GetFloatValue(), attr.Parameters.ElementAtOrDefault(1).GetFloatValue(), attr.Parameters.ElementAtOrDefault(2).GetFloatValue(), attr.Parameters.ElementAtOrDefault(3).GetFloatValue());

            if (type == typeof(Color4))
                return new Color4(attr.Parameters.ElementAtOrDefault(0).GetFloatValue(), attr.Parameters.ElementAtOrDefault(1).GetFloatValue(), attr.Parameters.ElementAtOrDefault(2).GetFloatValue(), attr.Parameters.ElementAtOrDefault(3).GetFloatValue());

            if (type == typeof(bool))
                return attr.Parameters.ElementAtOrDefault(0).GetBoolDefault();

            if (type == typeof(int))
                return attr.Parameters.ElementAtOrDefault(0).GetIntValue();

            if (type == typeof(Int2))
                return new Int2(attr.Parameters.ElementAtOrDefault(0).GetIntValue(), attr.Parameters.ElementAtOrDefault(1).GetIntValue());

            if (type == typeof(Int3))
                return new Int3(attr.Parameters.ElementAtOrDefault(0).GetIntValue(), attr.Parameters.ElementAtOrDefault(1).GetIntValue(), attr.Parameters.ElementAtOrDefault(2).GetIntValue());

            if (type == typeof(Int4))
                return new Int4(attr.Parameters.ElementAtOrDefault(0).GetIntValue(), attr.Parameters.ElementAtOrDefault(1).GetIntValue(), attr.Parameters.ElementAtOrDefault(2).GetIntValue(), attr.Parameters.ElementAtOrDefault(3).GetIntValue());

            if (type == typeof(uint))
                return (uint)attr.Parameters.ElementAtOrDefault(0).GetIntValue();

            if (type == typeof(string))
                return attr.Parameters.ElementAtOrDefault(0).GetStringValue();

            return defaultVlaue ?? Activator.CreateInstance(type);
        }

        public static bool GetBoolDefault(this Expression e) => e is BoolLiteral l ? l.Value : default;

        /// <summary>
        /// The value of a number written as a literal, also when it is negated or computed from literals (like <c>-0.5</c> or <c>1.0 / 3</c>), 0 otherwise.
        /// An integer literal is a valid value of a float and the other way around, as in HLSL.
        /// </summary>
        public static double GetNumber(this Expression e) => e switch
        {
            _ when LiteralFolding.TryFold(e, out var value) => value.AsDouble,
            NumberLiteral l => l.DoubleValue, // a literal with a suffix (1.0f) has a type of its own and isn't folded
            PrefixExpression { Operator: Operator.Minus, Expression: var operand } => -operand.GetNumber(),
            _ => default
        };

        public static float GetFloatValue(this Expression e) => (float)e.GetNumber();
        public static int GetIntValue(this Expression e) => (int)e.GetNumber();
        public static uint GetUIntValue(this Expression e) => (uint)e.GetNumber();
        public static string GetStringValue(this Expression e) => e is StringLiteral l ? l.Value : default;

        public static Vector2 GetVector2(this Expression e)
        {
            if (e is VectorLiteral v)
                return new Vector2(v.Values[0].GetFloatValue(), v.Values[1].GetFloatValue());
            return default;
        }

        public static Vector3 GetVector3(this Expression e)
        {
            if (e is VectorLiteral v)
                return new Vector3(v.Values[0].GetFloatValue(), v.Values[1].GetFloatValue(), v.Values[2].GetFloatValue());
            return default;
        }

        public static Vector4 GetVector4(this Expression e)
        {
            if (e is VectorLiteral v)
                return new Vector4(v.Values[0].GetFloatValue(), v.Values[1].GetFloatValue(), v.Values[2].GetFloatValue(), v.Values[3].GetFloatValue());
            return default;
        }

        public static Int2 GetInt2(this Expression e)
        {
            if (e is VectorLiteral v)
                return new Int2(v.Values[0].GetIntValue(), v.Values[1].GetIntValue());
            return default;
        }

        public static Int3 GetInt3(this Expression e)
        {
            if (e is VectorLiteral v)
                return new Int3(v.Values[0].GetIntValue(), v.Values[1].GetIntValue(), v.Values[2].GetIntValue());
            return default;
        }

        public static Int4 GetInt4(this Expression e)
        {
            if (e is VectorLiteral v)
                return new Int4(v.Values[0].GetIntValue(), v.Values[1].GetIntValue(), v.Values[2].GetIntValue(), v.Values[3].GetIntValue());
            return default;
        }
    }
}

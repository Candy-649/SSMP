using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;

namespace SSMP.Game.Client.Entity.Action;

// The variables of its state machine that an action is given for numbers, points and switches
internal static partial class FsmReader {
    /// <summary>
    /// The fields of each kind of action by which it is given numbers, points and switches, by type (see
    /// <see cref="ValueFieldsOf"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> ValueFields = new();

    /// <summary>
    /// The fields of each kind of action by which it is given a row of numbers, points or switches, by type (see
    /// <see cref="ValueVariablesOf"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> ValueRowFields = new();

    /// <summary>
    /// The fields of each kind of action by which it may store a number, a point or a switch that it finds, by type
    /// (see <see cref="ValueVariablesStoredBy"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> StoredValueFields = new();

    /// <summary>
    /// How the names of the kinds of actions begin that look at something, and may store what they find in any variable
    /// that they are given (see <see cref="ValueVariablesStoredBy"/>).
    /// </summary>
    private static readonly string[] LookingKinds = ["Get", "Check", "Compare", "Has", "ListenFor"];

    /// <summary>
    /// The kinds of FSM values that hold a number, a point or a switch (see <see cref="ValueFieldsOf"/>).
    /// </summary>
    private static readonly HashSet<Type> ValueKinds = [
        typeof(FsmFloat), typeof(FsmInt), typeof(FsmBool), typeof(FsmVector2), typeof(FsmVector3)
    ];

    /// <summary>
    /// The fields of a kind of action by which it is given numbers, points and switches.
    /// </summary>
    private static FieldInfo[] ValueFieldsOf(Type type) {
        if (!ValueFields.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(
                type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                field => ValueKinds.Contains(field.FieldType)
            );
            ValueFields[type] = fields;
        }

        return fields;
    }

    /// <summary>
    /// The names of the variables of its FSM that an action is given for a number, a point or a switch, alone or in a
    /// row, which it reads or stores.
    /// </summary>
    internal static IEnumerable<string> ValueVariablesOf(FsmStateAction action) {
        foreach (var field in ValueFieldsOf(action.GetType())) {
            if (field.GetValue(action) is NamedVariable { UseVariable: true, Name.Length: > 0 } variable) {
                yield return variable.Name;
            }
        }

        foreach (var field in FieldsOf(action.GetType(), ValueRowFields, IsValueRow)) {
            if (field.GetValue(action) is not NamedVariable[] variables) {
                continue;
            }

            foreach (var variable in variables) {
                if (variable is { UseVariable: true, Name.Length: > 0 }) {
                    yield return variable.Name;
                }
            }
        }

        static bool IsValueRow(FieldInfo field) {
            return field.FieldType.IsArray && ValueKinds.Contains(field.FieldType.GetElementType()!);
        }
    }

    /// <summary>
    /// The names of the variables of its FSM in which an action may store a number, a point or a switch that it finds:
    /// those given where what it finds goes, or where the game takes a variable alone, as it does nearly wherever an
    /// action stores something, and every one that an action is given which looks at something (see
    /// <see cref="LookingKinds"/>). A number that an action only reads, like the height at which it puts its object, is
    /// none of them, nor the switch by which one is on or off (activeBool).
    /// </summary>
    internal static IEnumerable<string> ValueVariablesStoredBy(FsmStateAction action) {
        foreach (var field in FieldsOf(action.GetType(), StoredValueFields, IsStored)) {
            switch (field.GetValue(action)) {
                case NamedVariable { UseVariable: true, Name.Length: > 0 } variable:
                    yield return variable.Name;
                    break;
                case FsmVar { useVariable: true, variableName.Length: > 0 } variable:
                    yield return variable.variableName;
                    break;
            }
        }

        static bool IsStored(FieldInfo field) {
            return (ValueKinds.Contains(field.FieldType) || field.FieldType == typeof(FsmVar)) &&
                   !field.Name.Equals("activeBool", StringComparison.OrdinalIgnoreCase) &&
                   (field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase) ||
                    field.GetCustomAttribute<UIHintAttribute>()?.Hint == UIHint.Variable ||
                    Array.Exists(
                        LookingKinds, each => field.ReflectedType!.Name.StartsWith(each, StringComparison.Ordinal)
                    ));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// Compiles the game's code on a spare core while the menus and the map load. .NET compiles each
/// method the first time it runs, on the thread that runs it: in a match that was the game's
/// thread, so the first think of each computer routine, the first unit trained of a kind and the
/// like each held up a frame (10 ms for 61 methods when the computer players first planned their
/// buildings 24 seconds into an 8-player match, and 340 ms in the match's first two seconds).
/// Code made ready beforehand (ReadyToRun) does not help here: Godot loads the game's assemblies
/// from memory, where .NET does not use it.
/// <para>
/// Besides the game's own methods, what they call is compiled a few calls down: generic library
/// code is compiled anew for each kind it is used with (a dictionary keyed by a pair of numbers, a
/// list of plan entries), and Godot's own interface code is not precompiled either.
/// </para>
/// <para>
/// Compiling a method this way also runs its class's static constructor, on this thread and
/// usually before the game's thread first uses the class. So static fields must not take their
/// values from anything that is set up later (settings, command-line options, the loaded game
/// files) or that only the game's thread may touch (nodes in the scene tree): give such values out
/// lazily, or set them from the game's thread; Godot resources are made lazily too (the match-end
/// fonts). Colours, tables and patterns are fine. A match recorded with the warm-up plays back
/// with the same checksums in a copy started with <c>--no-warm-up</c>.
/// </para>
/// </summary>
internal static class CodeWarmUp
{
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>How many calls down code is followed from the game's own methods.</summary>
    private const int CallDepth = 3;

    private static readonly OpCode[] OneByteCodes = new OpCode[256];
    private static readonly OpCode[] TwoByteCodes = new OpCode[256];
    private static readonly bool[] OneByteKnown = new bool[256];
    private static readonly bool[] TwoByteKnown = new bool[256];

    static CodeWarmUp()
    {
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode code)
            {
                continue;
            }

            ushort value = (ushort)code.Value;
            if (value < 0x100)
            {
                OneByteCodes[value] = code;
                OneByteKnown[value] = true;
            }
            else if ((value & 0xff00) == 0xfe00)
            {
                TwoByteCodes[value & 0xff] = code;
                TwoByteKnown[value & 0xff] = true;
            }
        }
    }

    /// <summary>Starts compiling on a background thread; returns at once.</summary>
    public static void Start()
    {
        var thread = new Thread(Run)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Code warm-up",
        };
        thread.Start();
    }

    private static void Run()
    {
        var clock = Stopwatch.StartNew();
        var seen = new HashSet<(IntPtr, IntPtr)>();
        var frontier = new List<MethodBase>();
        int own = 0;
        // The match's own code first (the rules, then the view and the computer players), then
        // the network and the readers of the original's files.
        Assembly[] assemblies =
        {
            typeof(OpenEDMW.Sim.SimWorld).Assembly,
            typeof(CodeWarmUp).Assembly,
            typeof(OpenEDMW.Net.MultiplayerSession).Assembly,
            typeof(OpenEDMW.Assets.Archives.SsaArchive).Assembly,
        };

        foreach (Assembly assembly in assemblies)
        {
            foreach (Type type in TypesOf(assembly))
            {
                if (type.ContainsGenericParameters)
                {
                    // A generic class of the game's compiles for each kind it is used with, when
                    // the calls to it are followed below.
                    continue;
                }

                foreach (MethodBase method in MethodsOf(type))
                {
                    if (Seen(seen, method) && Prepare(method))
                    {
                        own++;
                        frontier.Add(method);
                    }
                }
            }
        }

        long ownMs = clock.ElapsedMilliseconds;
        int called = 0;
        var next = new List<MethodBase>();
        for (int depth = 0; depth < CallDepth && frontier.Count > 0; depth++)
        {
            next.Clear();
            foreach (MethodBase method in frontier)
            {
                foreach (MethodBase callee in CallsIn(method))
                {
                    if (!Seen(seen, callee) || !Prepare(callee))
                    {
                        continue;
                    }

                    called++;
                    if (WorthFollowing(callee))
                    {
                        next.Add(callee);
                    }
                }
            }

            (frontier, next) = (next, frontier);
        }

        GD.Print($"Code warm-up: {own} methods of the game in {ownMs} ms, then {called} methods they call in {clock.ElapsedMilliseconds - ownMs} ms.");
    }

    /// <summary>True the first time a method (with the kinds it is used with) comes up.</summary>
    private static bool Seen(HashSet<(IntPtr, IntPtr)> seen, MethodBase method) =>
        method.DeclaringType is { } declaring && seen.Add((method.MethodHandle.Value, declaring.TypeHandle.Value));

    /// <summary>
    /// Whether the calls in a method are worth following: generic code compiled for the kinds it is
    /// used with, and code outside .NET's own assemblies (Godot's), which come precompiled.
    /// </summary>
    private static bool WorthFollowing(MethodBase method)
    {
        if (method.IsGenericMethod || method.DeclaringType is { IsConstructedGenericType: true })
        {
            return true;
        }

        string? name = method.Module.Assembly.GetName().Name;
        return name is not null && !name.StartsWith("System", StringComparison.Ordinal)
            && !name.StartsWith("Microsoft", StringComparison.Ordinal) && name != "mscorlib" && name != "netstandard";
    }

    /// <summary>Compiles a method (for the kinds it is used with); false when it cannot be.</summary>
    private static bool Prepare(MethodBase method)
    {
        if (method.IsAbstract || method.ContainsGenericParameters || method.DeclaringType is not { } declaring
            || (method.Attributes & MethodAttributes.PinvokeImpl) != 0
            || (method.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime | MethodImplAttributes.Native)) != 0
            || (method is ConstructorInfo && method.IsStatic))
        {
            // (A type's static constructor runs once, when the type is first used: not worth it.)
            return false;
        }

        var instantiation = new List<RuntimeTypeHandle>();
        if (declaring.IsConstructedGenericType)
        {
            foreach (Type argument in declaring.GetGenericArguments())
            {
                instantiation.Add(argument.TypeHandle);
            }
        }

        if (method.IsGenericMethod)
        {
            foreach (Type argument in method.GetGenericArguments())
            {
                instantiation.Add(argument.TypeHandle);
            }
        }

        try
        {
            RuntimeHelpers.PrepareMethod(method.MethodHandle, instantiation.Count > 0 ? instantiation.ToArray() : null);
            return true;
        }
        catch (Exception)
        {
            // A method the runtime will not compile ahead of its first call compiles then, as it
            // always did.
            return false;
        }
    }

    private static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException partly)
        {
            var loaded = new List<Type>();
            foreach (Type? type in partly.Types)
            {
                if (type is not null)
                {
                    loaded.Add(type);
                }
            }

            return loaded;
        }
    }

    private static IEnumerable<MethodBase> MethodsOf(Type type)
    {
        foreach (MethodInfo method in type.GetMethods(Declared))
        {
            yield return method;
        }

        foreach (ConstructorInfo constructor in type.GetConstructors(Declared))
        {
            yield return constructor;
        }
    }

    /// <summary>
    /// The methods a method's code calls, makes a delegate of or creates an object with, as far as
    /// the code tells (a call through an interface or a base class is not followed, but one on a
    /// value type, as in a loop over a list, is).
    /// </summary>
    private static IEnumerable<MethodBase> CallsIn(MethodBase method)
    {
        byte[]? code;
        try
        {
            code = method.GetMethodBody()?.GetILAsByteArray();
        }
        catch (Exception)
        {
            yield break;
        }

        if (code is null)
        {
            yield break;
        }

        Module module = method.Module;
        Type[]? typeArguments = method.DeclaringType is { IsGenericType: true } declaring ? declaring.GetGenericArguments() : null;
        Type[]? methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        Type? constrained = null;
        int at = 0;
        while (at < code.Length)
        {
            OpCode op;
            byte first = code[at++];
            if (first == 0xfe)
            {
                if (at >= code.Length || !TwoByteKnown[code[at]])
                {
                    yield break;
                }

                op = TwoByteCodes[code[at++]];
            }
            else if (OneByteKnown[first])
            {
                op = OneByteCodes[first];
            }
            else
            {
                yield break;
            }

            int operand = op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                _ => 4,
            };
            if (at + operand > code.Length)
            {
                yield break;
            }

            if (op.OperandType == OperandType.InlineSwitch)
            {
                at += 4 + (4 * BitConverter.ToInt32(code, at));
                continue;
            }

            int token = operand == 4 ? BitConverter.ToInt32(code, at) : 0;
            at += operand;
            if (op == OpCodes.Constrained)
            {
                constrained = Resolve(() => module.ResolveType(token, typeArguments, methodArguments));
                continue;
            }

            if (op.OperandType != OperandType.InlineMethod)
            {
                continue;
            }

            MethodBase? callee = Resolve(() => module.ResolveMethod(token, typeArguments, methodArguments));
            if (callee is not null && constrained is { IsValueType: true })
            {
                // A call on a value type through an interface or object (an enumerator's Dispose at
                // the end of a loop): the value type's own method.
                callee = ImplementationOn(constrained, callee);
            }

            constrained = null;
            if (callee is not null && !callee.ContainsGenericParameters)
            {
                yield return callee;
            }
        }
    }

    /// <summary>The method of a value type that a call made through an interface or object reaches, or null.</summary>
    private static MethodBase? ImplementationOn(Type valueType, MethodBase called)
    {
        if (called.DeclaringType is not { } declaring || called is not MethodInfo calledInfo)
        {
            return null;
        }

        if (declaring.IsInterface)
        {
            return Resolve(() =>
            {
                InterfaceMapping map = valueType.GetInterfaceMap(declaring);
                int index = Array.IndexOf(map.InterfaceMethods, calledInfo);
                return index >= 0 ? map.TargetMethods[index] : null;
            });
        }

        ParameterInfo[] parameters = called.GetParameters();
        var kinds = new Type[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            kinds[i] = parameters[i].ParameterType;
        }

        return Resolve(() => valueType.GetMethod(called.Name, BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, kinds, null));
    }

    private static T? Resolve<T>(Func<T?> find)
        where T : class
    {
        try
        {
            return find();
        }
        catch (Exception)
        {
            // (Something this reader cannot place: left to its first call.)
            return null;
        }
    }
}

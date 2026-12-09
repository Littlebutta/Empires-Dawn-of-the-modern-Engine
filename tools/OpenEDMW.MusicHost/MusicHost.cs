// OpenEDMW music host.
//
// The original game's music is Microsoft DirectMusic content: scripts, styles, chord maps and a
// sampled instrument collection that react to how much fighting is going on. Windows still ships
// the DirectMusic runtime that plays it, but only as 32-bit libraries, so the 64-bit game client
// cannot load it. This small 32-bit program hosts DirectMusic and takes commands, one per line,
// on standard input:
//
//   init [window handle]      start DirectMusic (the handle ties sound focus to the game window)
//   dls <full path>           register the instrument collection the scripts refer to
//   path <full path>          use an audio path file (the game's Reverb.aud)
//   load <full path>          load a music script (.spt) and get it ready
//   set <variable> <number>   set a script variable, for example Action
//   call <routine>            call a script routine, for example Init or ActionTransition
//   volume <hundredths of dB> set the volume, 0 is full and -10000 is silent
//   unload                    stop and release the loaded script
//   quit                      shut down
//
// Every command is answered with one line that starts with "ok" or "error".
//
// It is plain C# 5 with no dependencies so that the compiler that is part of every Windows
// installation can build it: see run-viewer.bat. It reads nothing but the files it is told to.
using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace OpenEDMW.MusicHost
{
    internal static class Program
    {
        private const int ObjectDescSize = 848;
        private const int ObjectDescFileNameOffset = 312;
        private const int ErrorInfoSize = 16 + (4 * 520);
        private const int ErrorInfoDescriptionOffset = 16 + (2 * 520);

        private const uint ObjClass = 0x002;
        private const uint ObjFileName = 0x010;
        private const uint ObjFullPath = 0x020;
        private const uint PathSharedStereoPlusReverb = 1;
        private const uint AudioFeaturesAll = 0x3F;
        private const uint ClsctxInprocServer = 1;

        private static readonly Guid ClsidLoader = new Guid("d2ac2892-b39b-11d1-8704-00600893b1bd");
        private static readonly Guid ClsidPerformance = new Guid("d2ac2881-b39b-11d1-8704-00600893b1bd");
        private static readonly Guid ClsidScript = new Guid("810b5013-e88d-11d2-8bc1-00600893b1b6");
        private static readonly Guid ClsidCollection = new Guid("480ff4b0-28b2-11d1-bef7-00c04fbf8fef");
        private static readonly Guid ClsidAudioPathConfig = new Guid("ee0b9ca0-a81e-11d3-9bd1-0080c7150a74");
        private static readonly Guid GuidAllTypes = new Guid("d2ac2893-b39b-11d1-8704-00600893b1bd");
        private static readonly Guid IidLoader8 = new Guid("19e7c08c-0a44-4e6a-a116-595a7cd5de8c");
        private static readonly Guid IidPerformance8 = new Guid("679c4137-c62e-4147-b2b4-9d569acb254c");
        private static readonly Guid IidScript = new Guid("2252373a-5814-489b-8209-31fedebaf137");
        private static readonly Guid IidUnknown = new Guid("00000000-0000-0000-c000-000000000046");

        private static IntPtr loader;
        private static IntPtr performance;
        private static IntPtr audioPath;
        private static IntPtr script;
        private static IntPtr errorInfo;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ReleaseCall(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PointerCall(IntPtr self, IntPtr value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int NoArgumentCall(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetSearchDirectoryCall(IntPtr self, ref Guid classId, [MarshalAs(UnmanagedType.LPWStr)] string path, int clear);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int LoadObjectFromFileCall(IntPtr self, ref Guid classId, ref Guid interfaceId, [MarshalAs(UnmanagedType.LPWStr)] string path, out IntPtr loaded);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int InitAudioCall(IntPtr self, IntPtr directMusic, IntPtr directSound, IntPtr window, uint pathType, uint channelCount, uint flags, IntPtr parameters);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int StopExCall(IntPtr self, IntPtr objectToStop, long stopTime, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateAudioPathCall(IntPtr self, IntPtr config, int activate, out IntPtr path);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetPointerCall(IntPtr self, out IntPtr value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetVolumeCall(IntPtr self, int volume, uint duration);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ScriptInitCall(IntPtr self, IntPtr performance, IntPtr errorInfo);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CallRoutineCall(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr errorInfo);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetVariableNumberCall(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string name, int value, IntPtr errorInfo);

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr reserved, uint model);

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context, ref Guid interfaceId, out IntPtr created);

        private static int Main()
        {
            if (IntPtr.Size != 4)
            {
                Console.WriteLine("error this program must run as a 32-bit process");
                return 2;
            }

            // Paths may hold any character, so both directions are UTF-8 whatever the console is set to.
            Console.InputEncoding = new System.Text.UTF8Encoding(false);
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            Console.WriteLine("ok ready");
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                // Some launchers put a byte-order mark in front of the first line.
                line = line.Trim().TrimStart('\uFEFF');
                if (line.Length == 0)
                {
                    continue;
                }

                int space = line.IndexOf(' ');
                string command = (space < 0 ? line : line.Substring(0, space)).ToLowerInvariant();
                string argument = space < 0 ? string.Empty : line.Substring(space + 1).Trim();
                if (command == "quit")
                {
                    break;
                }

                string answer;
                try
                {
                    answer = Run(command, argument);
                }
                catch (Exception problem)
                {
                    answer = "error " + problem.GetType().Name + ": " + problem.Message;
                }

                Console.WriteLine(answer);
                Console.Out.Flush();
            }

            Shutdown();
            Console.WriteLine("ok bye");
            return 0;
        }

        private static string Run(string command, string argument)
        {
            switch (command)
            {
                case "init":
                    return Init(argument);
                case "dls":
                    return RegisterCollection(argument);
                case "path":
                    return UseAudioPath(argument);
                case "load":
                    return Load(argument);
                case "set":
                    return SetVariable(argument);
                case "call":
                    return CallRoutine(argument);
                case "volume":
                    return SetVolume(argument);
                case "unload":
                    Unload();
                    return "ok unloaded";
                default:
                    return "error unknown command " + command;
            }
        }

        private static T Method<T>(IntPtr instance, int slot) where T : class
        {
            IntPtr table = Marshal.ReadIntPtr(instance);
            IntPtr entry = Marshal.ReadIntPtr(table, slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(entry, typeof(T));
        }

        private static void Release(ref IntPtr instance)
        {
            if (instance != IntPtr.Zero)
            {
                Method<ReleaseCall>(instance, 2)(instance);
                instance = IntPtr.Zero;
            }
        }

        private static string Result(int result, string what)
        {
            return result >= 0
                ? "ok " + what
                : "error " + what + " failed with 0x" + result.ToString("X8", CultureInfo.InvariantCulture);
        }

        private static string Init(string argument)
        {
            if (performance != IntPtr.Zero)
            {
                return "ok already started";
            }

            long window;
            if (!long.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out window))
            {
                window = 0;
            }

            CoInitializeEx(IntPtr.Zero, 0);
            Guid classId = ClsidLoader;
            Guid interfaceId = IidLoader8;
            int result = CoCreateInstance(ref classId, IntPtr.Zero, ClsctxInprocServer, ref interfaceId, out loader);
            if (result < 0)
            {
                return Result(result, "creating the DirectMusic loader");
            }

            classId = ClsidPerformance;
            interfaceId = IidPerformance8;
            result = CoCreateInstance(ref classId, IntPtr.Zero, ClsctxInprocServer, ref interfaceId, out performance);
            if (result < 0)
            {
                return Result(result, "creating the DirectMusic performance");
            }

            // Slot 44 is IDirectMusicPerformance8::InitAudio.
            result = Method<InitAudioCall>(performance, 44)(
                performance, IntPtr.Zero, IntPtr.Zero, new IntPtr(window), PathSharedStereoPlusReverb, 64, AudioFeaturesAll, IntPtr.Zero);
            if (result < 0)
            {
                Release(ref performance);
                return Result(result, "starting audio");
            }

            errorInfo = Marshal.AllocHGlobal(ErrorInfoSize);
            return "ok started";
        }

        private static string RegisterCollection(string path)
        {
            if (loader == IntPtr.Zero)
            {
                return "error not started";
            }

            if (!File.Exists(path))
            {
                return "error file not found: " + path;
            }

            // DMUS_OBJECTDESC: size, valid fields, object id, class id, date, version, name, category, file name, memory, stream.
            IntPtr description = Marshal.AllocHGlobal(ObjectDescSize);
            try
            {
                for (int i = 0; i < ObjectDescSize; i += 4)
                {
                    Marshal.WriteInt32(description, i, 0);
                }

                Marshal.WriteInt32(description, 0, ObjectDescSize);
                Marshal.WriteInt32(description, 4, (int)(ObjClass | ObjFileName | ObjFullPath));
                byte[] classBytes = ClsidCollection.ToByteArray();
                Marshal.Copy(classBytes, 0, new IntPtr(description.ToInt64() + 24), classBytes.Length);
                if (path.Length >= 260)
                {
                    return "error path too long";
                }

                char[] characters = path.ToCharArray();
                Marshal.Copy(characters, 0, new IntPtr(description.ToInt64() + ObjectDescFileNameOffset), characters.Length);

                // Slot 4 is IDirectMusicLoader::SetObject; it reads the file's own id so that
                // references by id in the scripts find it.
                int result = Method<PointerCall>(loader, 4)(loader, description);
                return Result(result, "registering instruments");
            }
            finally
            {
                Marshal.FreeHGlobal(description);
            }
        }

        private static string UseAudioPath(string path)
        {
            if (performance == IntPtr.Zero)
            {
                return "error not started";
            }

            IntPtr config;
            Guid classId = ClsidAudioPathConfig;
            Guid interfaceId = IidUnknown;
            int result = Method<LoadObjectFromFileCall>(loader, 14)(loader, ref classId, ref interfaceId, path, out config);
            if (result < 0)
            {
                return Result(result, "loading the audio path");
            }

            IntPtr created;
            result = Method<CreateAudioPathCall>(performance, 48)(performance, config, 1, out created);
            Release(ref config);
            if (result < 0)
            {
                return Result(result, "creating the audio path");
            }

            result = Method<PointerCall>(performance, 50)(performance, created);
            if (result < 0)
            {
                Release(ref created);
                return Result(result, "selecting the audio path");
            }

            Release(ref audioPath);
            audioPath = created;
            return "ok audio path in use";
        }

        private static string Load(string path)
        {
            if (performance == IntPtr.Zero)
            {
                return "error not started";
            }

            if (!File.Exists(path))
            {
                return "error file not found: " + path;
            }

            Unload();
            Guid allTypes = GuidAllTypes;
            Method<SetSearchDirectoryCall>(loader, 5)(loader, ref allTypes, Path.GetDirectoryName(path), 0);

            Guid classId = ClsidScript;
            Guid interfaceId = IidScript;
            int result = Method<LoadObjectFromFileCall>(loader, 14)(loader, ref classId, ref interfaceId, path, out script);
            if (result < 0)
            {
                script = IntPtr.Zero;
                return Result(result, "loading the script");
            }

            ClearError();
            result = Method<ScriptInitCall>(script, 3)(script, performance, errorInfo);
            if (result < 0)
            {
                string failure = ScriptResult(result, "preparing the script");
                Release(ref script);
                return failure;
            }

            return "ok loaded " + Path.GetFileName(path) + (result != 0 ? " (code 0x" + result.ToString("X8", CultureInfo.InvariantCulture) + ")" : string.Empty);
        }

        private static string SetVariable(string argument)
        {
            if (script == IntPtr.Zero)
            {
                return "error nothing loaded";
            }

            string[] parts = argument.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int value;
            if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return "error expected a variable name and a whole number";
            }

            ClearError();
            int result = Method<SetVariableNumberCall>(script, 7)(script, parts[0], value, errorInfo);
            return ScriptResult(result, "set " + parts[0]);
        }

        private static string CallRoutine(string name)
        {
            if (script == IntPtr.Zero)
            {
                return "error nothing loaded";
            }

            if (name.Length == 0)
            {
                return "error expected a routine name";
            }

            ClearError();
            int result = Method<CallRoutineCall>(script, 4)(script, name, errorInfo);
            return ScriptResult(result, "call " + name);
        }

        private static string SetVolume(string argument)
        {
            if (performance == IntPtr.Zero)
            {
                return "error not started";
            }

            int volume;
            if (!int.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out volume))
            {
                return "error expected a whole number";
            }

            IntPtr path = audioPath;
            bool borrowed = false;
            if (path == IntPtr.Zero)
            {
                // Slot 51 is GetDefaultAudioPath.
                int found = Method<GetPointerCall>(performance, 51)(performance, out path);
                if (found < 0 || path == IntPtr.Zero)
                {
                    return Result(found, "finding the audio path");
                }

                borrowed = true;
            }

            int result = Method<SetVolumeCall>(path, 5)(path, Math.Max(-9600, Math.Min(0, volume)), 0);
            if (borrowed)
            {
                Release(ref path);
            }

            return Result(result, "volume");
        }

        private static void ClearError()
        {
            for (int i = 0; i < ErrorInfoSize; i += 4)
            {
                Marshal.WriteInt32(errorInfo, i, 0);
            }

            Marshal.WriteInt32(errorInfo, 0, ErrorInfoSize);
        }

        private static string ScriptResult(int result, string what)
        {
            if (result >= 0)
            {
                return "ok " + what;
            }

            string description = Marshal.PtrToStringUni(new IntPtr(errorInfo.ToInt64() + ErrorInfoDescriptionOffset)) ?? string.Empty;
            int line = Marshal.ReadInt32(errorInfo, 8);
            return Result(result, what) + (description.Length > 0 ? " (line " + line.ToString(CultureInfo.InvariantCulture) + ": " + description + ")" : string.Empty);
        }

        private static void Unload()
        {
            if (performance != IntPtr.Zero)
            {
                // Slot 46 is StopEx; no object means everything that is playing.
                Method<StopExCall>(performance, 46)(performance, IntPtr.Zero, 0, 0);
            }

            Release(ref script);
            if (loader != IntPtr.Zero)
            {
                // Slot 12 is CollectGarbage; it returns nothing.
                Method<NoArgumentCall>(loader, 12)(loader);
            }
        }

        private static void Shutdown()
        {
            Unload();
            Release(ref audioPath);
            if (performance != IntPtr.Zero)
            {
                // Slot 38 is CloseDown.
                Method<NoArgumentCall>(performance, 38)(performance);
            }

            Release(ref performance);
            Release(ref loader);
            if (errorInfo != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(errorInfo);
                errorInfo = IntPtr.Zero;
            }
        }
    }
}

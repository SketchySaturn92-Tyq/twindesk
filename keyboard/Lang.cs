using System;
using System.IO;

namespace TwinDesk
{
    internal static class Lang
    {
        static bool english;
        static bool loaded;
        static readonly string[] ZhSides = { "左侧", "右侧", "上方", "下方" };
        static readonly string[] EnSides = { "Left", "Right", "Top", "Bottom" };
        static readonly string[] ZhEdges = { "左", "右", "上", "下" };
        static readonly string[] EnEdges = { "left", "right", "top", "bottom" };

        public static event Action Changed;

        static string FilePath
        {
            get { return Path.Combine(Device.DataFolder, "language.txt"); }
        }

        public static bool English
        {
            get
            {
                if (!loaded) Load();
                return english;
            }
        }

        public static void Load()
        {
            loaded = true;
            try
            {
                string path = FilePath;
                if (File.Exists(path))
                    english = string.Equals(File.ReadAllText(path).Trim(), "en", StringComparison.OrdinalIgnoreCase);
                else
                    english = false;
            }
            catch
            {
                english = false;
            }
        }

        public static void Set(bool useEnglish, bool persist = true)
        {
            loaded = true;
            bool changed = english != useEnglish;
            english = useEnglish;
            if (persist)
            {
                try
                {
                    Directory.CreateDirectory(Device.DataFolder);
                    string path = FilePath, tmp = path + ".tmp";
                    File.WriteAllText(tmp, english ? "en" : "zh");
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                catch { }
            }
            if (changed)
            {
                var cb = Changed;
                if (cb != null) cb();
            }
        }

        public static string T(string zh, string en)
        {
            return English ? en : zh;
        }

        public static string[] Sides
        {
            get { return English ? EnSides : ZhSides; }
        }

        public static string[] Edges
        {
            get { return English ? EnEdges : ZhEdges; }
        }
    }
}

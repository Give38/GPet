using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TaskbarCompanion
{
    static class JsonUtil
    {
        public static string ReadTextSmart(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

            try
            {
                UTF8Encoding strict = new UTF8Encoding(false, true);
                return strict.GetString(bytes);
            }
            catch
            {
                return Encoding.Default.GetString(bytes);
            }
        }

        public static Dictionary<string, object> ParseObject(string text)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 32 * 1024 * 1024;
            return serializer.DeserializeObject(text) as Dictionary<string, object>;
        }

        public static Dictionary<string, object> AsDict(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static object Get(Dictionary<string, object> dict, string key)
        {
            object value;
            if (dict != null && dict.TryGetValue(key, out value))
                return value;
            return null;
        }

        public static string GetString(Dictionary<string, object> dict, string key)
        {
            object value = Get(dict, key);
            if (value == null)
                return "";
            string s = value as string;
            if (s != null)
                return s;
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        public static int GetInt(Dictionary<string, object> dict, string key, int fallback)
        {
            object value = Get(dict, key);
            if (value == null)
                return fallback;
            try
            {
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                int parsed;
                if (int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out parsed))
                    return parsed;
                return fallback;
            }
        }

        public static double GetDouble(Dictionary<string, object> dict, string key, double fallback)
        {
            object value = Get(dict, key);
            if (value == null)
                return fallback;
            try
            {
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                double parsed;
                if (double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                    return parsed;
                return fallback;
            }
        }

        public static bool GetBool(Dictionary<string, object> dict, string key,
            bool fallback)
        {
            object value = Get(dict, key);
            if (value == null)
                return fallback;
            if (value is bool)
                return (bool)value;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            bool parsed;
            if (bool.TryParse(text, out parsed))
                return parsed;
            return fallback;
        }

        public static string Quote(string value)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            return serializer.Serialize(value == null ? "" : value);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace CanvasTrace.Core
{
    /// <summary>
    /// Enables standalone single-headset usage on Meta Quest 3S without needing a laptop/phone:
    /// Scans Quest folders (Pictures/CanvasTrace, Pictures, Download, persistentDataPath)
    /// for reference images (.png, .jpg, .jpeg) and loads them into Texture2D for GPU contour extraction.
    /// </summary>
    public class QuestLocalImageLoader : MonoBehaviour
    {
        public struct LocalImageEntry
        {
            public string FileName;
            public string FullPath;
            public DateTime LastModified;
        }

        private readonly List<LocalImageEntry> _entries = new List<LocalImageEntry>();
        private int _currentIndex = -1;

        public IReadOnlyList<LocalImageEntry> Entries => _entries;

        public int RefreshImageList()
        {
            _entries.Clear();
            var candidateDirs = new List<string>
            {
                Path.Combine(Application.persistentDataPath, "Sketches"),
                Application.persistentDataPath
            };

#if UNITY_ANDROID && !UNITY_EDITOR
            candidateDirs.Insert(0, "/sdcard/Pictures/CanvasTrace");
            candidateDirs.Insert(1, "/sdcard/Download");
            candidateDirs.Insert(2, "/sdcard/Pictures");
            candidateDirs.Insert(3, "/sdcard/Oculus/Screenshots");
#endif

            string persistentSketchesDir = Path.Combine(Application.persistentDataPath, "Sketches");
            if (!Directory.Exists(persistentSketchesDir))
            {
                try { Directory.CreateDirectory(persistentSketchesDir); } catch { /* ignore */ }
            }

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] allowedExts = { ".png", ".jpg", ".jpeg" };

            foreach (string dir in candidateDirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;

                try
                {
                    string[] files = Directory.GetFiles(dir);
                    foreach (string file in files)
                    {
                        string ext = Path.GetExtension(file);
                        if (Array.IndexOf(allowedExts, ext?.ToLowerInvariant()) < 0) continue;
                        if (!seenPaths.Add(Path.GetFullPath(file))) continue;

                        _entries.Add(new LocalImageEntry
                        {
                            FileName = Path.GetFileName(file),
                            FullPath = file,
                            LastModified = File.GetLastWriteTimeUtc(file)
                        });
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[CanvasTrace] Cannot scan folder '{dir}': {ex.Message}");
                }
            }

            _entries.Sort((a, b) => b.LastModified.CompareTo(a.LastModified));
            return _entries.Count;
        }

        public bool TryLoadNextImage(out Texture2D texture, out string label)
        {
            texture = null;
            label = string.Empty;

            if (_entries.Count == 0)
            {
                RefreshImageList();
            }

            if (_entries.Count == 0)
            {
                return false;
            }

            _currentIndex = (_currentIndex + 1) % _entries.Count;
            return TryLoadByIndex(_currentIndex, out texture, out label);
        }

        public bool TryLoadByIndex(int index, out Texture2D texture, out string label)
        {
            texture = null;
            label = string.Empty;
            if (index < 0 || index >= _entries.Count) return false;

            var entry = _entries[index];
            try
            {
                byte[] bytes = File.ReadAllBytes(entry.FullPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!tex.LoadImage(bytes))
                {
                    Destroy(tex);
                    return false;
                }
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                texture = tex;
                label = entry.FileName;
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[CanvasTrace] Failed to read image '{entry.FullPath}': {ex.Message}");
                return false;
            }
        }
    }
}

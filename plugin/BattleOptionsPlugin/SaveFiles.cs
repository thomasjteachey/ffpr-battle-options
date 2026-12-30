using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Il2CppSystems.Files;
using Last.Management;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // The save slots' files, the game's own and More Save Files' (MoreSaves.cs): where each is, whether it holds a save,
    // copying one and deleting one, with the text files a mod keeps beside a slot ("<mod tag>_<name>_<slot>.txt",
    // PrKit/SaveSidecars.cs). The kit's ManualSaveSlots does this for the game's 20 files only.
    static class SaveFiles
    {
        internal static string Folder => SaveSlotManager.Instance()?.GetSavePath();

        internal static bool HasSave(int slot)
        {
            if (!MoreSaves.IsFile(slot)) return false;
            try
            {
                // A slot can have data on disk with no entry in the system index.
                return PathOf(slot) is { } path && File.Exists(path);
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("save filename", e);
                return false;
            }
        }

        // the slot's file, null before the game knows its save folder
        internal static string PathOf(int slot)
        {
            var manager = SaveSlotManager.Instance();
            string folder = manager?.GetSavePath();
            return string.IsNullOrEmpty(folder) ? null : Resolve(folder, manager.FileName + slot + manager.Extension);
        }

        // As the game names it (its ConvertSha256, which ModSaves and MoreSaves redirect): a bare hashed name, or one in a folder.
        static string Resolve(string folder, string name)
        {
            string file = FileOperationUtility.ConvertSha256(name);
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            string path = string.IsNullOrEmpty(file) || Path.IsPathRooted(file) ? null : Path.GetFullPath(Path.Combine(root, file));
            if (path == null || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The game could not resolve a save filename.");
            return path;
        }

        internal static void Copy(int source, int destination, bool overwrite)
        {
            if (source == destination || !HasSave(source))
                throw new InvalidOperationException("Choose a saved file and a different destination.");
            Edit(source, destination, overwrite);
        }

        internal static void Delete(int slot)
        {
            if (!HasSave(slot)) throw new InvalidOperationException("This file is empty.");
            Edit(null, slot, true);
        }

        static void Edit(int? source, int destination, bool overwrite)
        {
            if (!ManualSaveSlots.CanEdit || !MoreSaves.IsFile(destination))
                throw new InvalidOperationException("This file cannot be changed.");
            if (source.HasValue && HasSave(destination) && !overwrite)
                throw new InvalidOperationException("The destination already has a save.");

            var manager = SaveSlotManager.Instance();
            var folder = manager.GetSavePath();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                throw new IOException("The save folder is unavailable.");
            var slots = manager.SaveSlotDataList;
            int index = 0;
            while (index < slots.Count && slots[index]?.Id != destination) index++;
            if (index == slots.Count) throw new InvalidOperationException("The save list is still loading.");

            string slotFile = PathOf(destination);
            string indexFile = Resolve(folder, manager.SystemFileName + manager.Extension);
            var newSlot = new SaveSlotData { Id = destination };
            byte[] slotBytes = null;
            if (source is int from)
            {
                var original = manager.GetTargetSaveSlotData(from);
                if (!File.Exists(PathOf(from)) || original == null ||
                    string.IsNullOrEmpty(original.UserData) || string.IsNullOrEmpty(original.MapData))
                    throw new IOException("The source file could not be read.");
                newSlot = JsonUtility.FromJson<SaveSlotData>(JsonUtility.ToJson(original));
                newSlot.Id = destination;
                slotBytes = Serialize(manager, folder, destination, newSlot);
                newSlot.CreateSlotListData();
            }

            bool hadEntry = manager.ExistenceSaveSlots.TryGetValue(destination, out bool existed);
            var oldSlot = slots[index];
            var originals = new Dictionary<string, byte[]>();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(slotFile));
                var beside = Sidecars(destination).ToDictionary(path => path, _ => (byte[])null);
                if (source is int with)
                    foreach (var path in Sidecars(with)) beside[Renamed(path, destination)] = File.ReadAllBytes(path);
                foreach (var (path, content) in beside) Change(originals, path, content);
                Change(originals, slotFile, slotBytes);
                originals.Add(indexFile, ReadIfPresent(indexFile));
                manager.ExistenceSaveSlots[destination] = source.HasValue;
                if (manager.SaveSlot() != FileOperationUtility.ResultCode.Success)
                    throw new IOException("The game could not update its save list.");
                slots[index] = newSlot;
            }
            catch
            {
                slots[index] = oldSlot;
                if (hadEntry) manager.ExistenceSaveSlots[destination] = existed;
                else manager.ExistenceSaveSlots.Remove(destination);
                foreach (var entry in originals.Reverse())
                    try { Write(entry.Key, entry.Value); }
                    catch (Exception e) { Kit.Warn($"[saves] Could not restore {Path.GetFileName(entry.Key)}: {e.Message}"); }
                throw;
            }
        }

        static byte[] Serialize(SaveSlotManager manager, string folder, int slot, SaveSlotData data)
        {
            // Let the game's local save writer produce the file before touching the destination.
            string staging = Path.Combine(folder, ".prkit-save-" + Guid.NewGuid().ToString("N"));
            string stagedFile = Resolve(staging, manager.FileName + slot + manager.Extension);
            // FileWrite doesn't create folders
            Directory.CreateDirectory(Path.GetDirectoryName(stagedFile));
            try
            {
                var result = FileOperationUtility.FileWrite(manager.FileName + slot, staging + Path.DirectorySeparatorChar,
                    manager.Extension, Encoding.UTF8.GetBytes(JsonUtility.ToJson(data)),
                    SaveSlotManager.Password, SaveSlotManager.Salt, SaveSlotManager.IterationCount);
                if (result != FileOperationUtility.ResultCode.Success)
                    throw new IOException("The game could not write the copy.");
                return File.ReadAllBytes(stagedFile);
            }
            finally
            {
                try { Directory.Delete(staging, true); }
                catch (Exception e) { Kit.Warn($"[saves] Could not remove {staging}: {e.Message}"); }
            }
        }

        // The files the running game's mod keeps beside a slot. They are in the save folder, or in the list's own folder for
        // a mod with one save list per seed. Another mod's files never travel with the slot: the tag must be the list's.
        internal static List<string> Sidecars(int slot)
        {
            var (tag, listFolder) = MoreSaves.Owner();
            string folder = listFolder == null ? Folder : Path.Combine(Folder, listFolder);
            return Directory.Exists(folder)
                ? Directory.GetFiles(folder, $"{tag}_*_{slot}.txt").ToList()
                : new List<string>();
        }

        internal static string Renamed(string sidecar, int slot) => sidecar.Substring(0, sidecar.LastIndexOf('_') + 1) + slot + ".txt";

        internal static byte[] ReadIfPresent(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

        static void Change(Dictionary<string, byte[]> originals, string path, byte[] content)
        {
            originals.Add(path, ReadIfPresent(path));
            Write(path, content);
        }

        // null deletes the file; else the file is whole at every moment
        internal static void Write(string path, byte[] content)
        {
            if (content == null)
            {
                File.Delete(path);
                return;
            }
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, content);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
    }
}

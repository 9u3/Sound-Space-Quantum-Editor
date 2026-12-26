using New_SSQE.NewMaps.Parsing;
using New_SSQE.Objects;
using New_SSQE.Objects.Other;

namespace New_SSQE.Collab
{
    internal enum ChangeKind
    {
        Add,
        Edit,
        Remove
    }

    /// <param name="Uid">The <see cref="MapObject.Uid"/> of the changed object</param>
    /// <param name="Data">The new state of the object, or null if it was removed</param>
    internal record ObjectChange(ChangeKind Kind, ulong Uid, string? Data);

    /// <summary>
    /// Keeps an object list identical between collaborators, as long as everyone receives every edit in the same order, including their own
    /// <para>Local edits show up instantly. Until one comes back, its objects are tracked as their last agreed state plus the local edits that are still on their way.</para>
    /// </summary>
    internal class ObjectSync<T> where T : MapObject
    {
        private class Tracked(string? agreed)
        {
            public string? Agreed = agreed;
            public readonly Queue<ObjectChange> Pending = [];
        }

        private readonly ObjectList<T> list;
        private readonly Action<List<ObjectChange>> send;
        private readonly Dictionary<ulong, Tracked> tracked = [];

        public ObjectSync(ObjectList<T> list, Action<List<ObjectChange>> send)
        {
            this.list = list;
            this.send = send;

            list.Edited += OnEdited;
        }

        public void Stop() => list.Edited -= OnEdited;

        private static string Serialize(T obj) => $"{obj.ID}|{obj.ToString()}";

        private static T? Deserialize(ulong uid, string data)
        {
            if (MOParser.Parse(null, TXT.ReadObjects(data)[0]) is not T obj)
                return null;

            obj.Uid = uid;
            return obj;
        }

        // Removing wins over editing, and only adding can bring an object back
        private static string? Apply(string? state, ObjectChange change) => change.Kind switch
        {
            ChangeKind.Add => change.Data,
            ChangeKind.Edit => state == null ? null : change.Data,
            _ => null
        };

        private void OnEdited(List<T> removed, List<T> added)
        {
            Dictionary<ulong, string> before = removed.ToDictionary(n => n.Uid, Serialize);
            List<ObjectChange> changes = [];

            foreach (T obj in added)
                changes.Add(new(before.ContainsKey(obj.Uid) ? ChangeKind.Edit : ChangeKind.Add, obj.Uid, Serialize(obj)));

            HashSet<ulong> kept = [.. added.Select(n => n.Uid)];
            changes.AddRange(before.Keys.Where(n => !kept.Contains(n)).Select(n => new ObjectChange(ChangeKind.Remove, n, null)));

            if (changes.Count == 0)
                return;

            foreach (ObjectChange change in changes)
            {
                if (!tracked.TryGetValue(change.Uid, out Tracked? state))
                    tracked[change.Uid] = state = new(before.GetValueOrDefault(change.Uid));
                state.Pending.Enqueue(change);
            }

            send(changes);
        }

        /// <summary>
        /// Applies the next edit in the shared order
        /// </summary>
        /// <param name="own">Whether this is an edit that was sent from here</param>
        public void Receive(List<ObjectChange> changes, bool own)
        {
            HashSet<ulong> uids = [.. changes.Select(n => n.Uid)];
            Dictionary<ulong, string> current = list.Where(n => uids.Contains(n.Uid)).ToDictionary(n => n.Uid, Serialize);
            Dictionary<ulong, string?> result = [];

            foreach (ObjectChange change in changes)
            {
                if (tracked.TryGetValue(change.Uid, out Tracked? state))
                {
                    state.Agreed = Apply(state.Agreed, change);

                    if (own)
                        state.Pending.Dequeue();
                    if (state.Pending.Count == 0)
                        tracked.Remove(change.Uid);

                    result[change.Uid] = state.Pending.Aggregate(state.Agreed, Apply);
                }
                else
                    result[change.Uid] = Apply(result.TryGetValue(change.Uid, out string? prev) ? prev : current.GetValueOrDefault(change.Uid), change);
            }

            // Objects that already match are left alone, so undo still recognizes them
            Dictionary<ulong, T?> replace = result
                .Where(n => n.Value != current.GetValueOrDefault(n.Key))
                .ToDictionary(n => n.Key, n => n.Value == null ? null : Deserialize(n.Key, n.Value));

            if (replace.Count > 0)
                list.ReplaceByUid(replace);
        }
    }
}

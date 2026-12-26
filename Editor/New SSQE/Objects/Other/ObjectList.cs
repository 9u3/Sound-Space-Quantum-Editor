using New_SSQE.EditHistory;
using New_SSQE.NewGUI.Windows;

namespace New_SSQE.Objects.Other
{
    internal class SelectionList<T> : List<T> where T : MapObject
    {
        public SelectionList() { }
        public SelectionList(int capacity) : base(capacity) { }
        public SelectionList(IEnumerable<T> collection) : base(collection) { }

        [Obsolete("Use ObjectList<T>.ClearSelection() instead.", true)]
        public new void Clear()
        {
            base.Clear();
        }
    }



    internal class ObjectList<T> : List<T> where T : MapObject
    {
        public ObjectList() : base() { }
        public ObjectList(int capacity) : base(capacity) { }
        public ObjectList(IEnumerable<T> collection) : base(collection) { }



        public List<int> BezierNodes = [];

        private SelectionList<T> _selected = [];
        public SelectionList<T> Selected
        {
            get => _selected;
            set
            {
                _selected = value;
                UpdateSelection();
            }
        }

        public void ClearSelected()
        {
            Selected = [];
        }



        public long GetClosest(float ms)
        {
            long closest = -1;

            for (int i = 0; i < Count; i++)
            {
                long cur = this[i].Ms;

                if (Math.Abs(cur - ms) < Math.Abs(closest - ms))
                    closest = cur;
            }

            return closest;
        }

        public void UpdateSelection()
        {
            for (int i = 0; i < Count; i++)
                this[i].Selected = false;
            for (int i = 0; i < Selected.Count; i++)
                Selected[i].Selected = true;
        }



        public (int, int) SearchRange(long start, long end)
        {
            int first = SearchFirst(start);
            int last = SearchLast(end);

            if (Count > 0 && this[last].Ms <= end && this[first].Ms >= start)
                last++;

            return (first, last);
        }

        public (int, int) SearchRange(float start, float end) => SearchRange((long)start, (long)end);

        public int SearchFirst(long key)
        {
            int first = 0;
            int count = Count - 1;

            int iter, step;

            while (count > 0)
            {
                step = count / 2;
                iter = first + step;

                if (this[iter].Ms < key)
                {
                    first = iter + 1;
                    count -= step + 1;
                }
                else
                    count = step;
            }

            return first;
        }

        public int SearchLast(long key)
        {
            int last = 0;
            int count = Count - 1;

            int iter, step;

            while (count > 0)
            {
                step = count / 2;
                iter = last + step;

                if (this[iter].Ms <= key)
                {
                    last = iter + 1;
                    count -= step + 1;
                }
                else
                    count = step;
            }

            return last;
        }



        public new void Clear()
        {
            base.Clear();
            Selected = [];
        }

        public new void Sort()
        {
            // Objects at the same time stay in creation order, so every collaborator sees and saves the same order
            Sort((x, y) => x.Ms != y.Ms ? x.Ms.CompareTo(y.Ms) : x.Uid.CompareTo(y.Uid));
            GuiWindowEditor.Timeline.RefreshInstances();
        }



        /// <summary>
        /// Raised after an edit, undo or redo with the objects it removed and added. An object that was changed is in both, with the same <see cref="MapObject.Uid"/>
        /// </summary>
        public event Action<List<T>, List<T>>? Edited;

        /// <summary>
        /// Swaps objects without adding to the edit history, keeping the current selection and bezier nodes
        /// </summary>
        /// <param name="objects">The new state of each object by its <see cref="MapObject.Uid"/>, or null to remove it</param>
        public void ReplaceByUid(Dictionary<ulong, T?> objects)
        {
            HashSet<ulong> selected = [.. Selected.Select(n => n.Uid)];
            List<ulong> nodes = GetNodeUids();

            RemoveAll(n => objects.ContainsKey(n.Uid));
            AddRange(objects.Values.OfType<T>());

            Sort();
            Selected = [.. this.Where(n => selected.Contains(n.Uid))];
            SetNodeUids(nodes);
        }

        private List<ulong> GetNodeUids() => [.. BezierNodes.Where(n => n < Count).Select(n => this[n].Uid)];

        private void SetNodeUids(List<ulong> uids)
        {
            BezierNodes = [];

            for (int i = 0; i < Count && BezierNodes.Count < uids.Count; i++)
                if (uids.Contains(this[i].Uid))
                    BezierNodes.Add(i);
        }

        // Objects that a collaborator changed or removed in the meantime are left as they are
        private void Replace(List<T> oldObjects, List<T> newObjects)
        {
            HashSet<T> toRemove = [.. oldObjects];
            List<T> removed = [.. this.Where(toRemove.Contains)];

            HashSet<ulong> blocked = [.. this.Select(n => n.Uid)];
            blocked.UnionWith(oldObjects.Select(n => n.Uid));
            blocked.ExceptWith(removed.Select(n => n.Uid));

            List<T> added = [.. newObjects.Where(n => !blocked.Contains(n.Uid))];

            RemoveAll(toRemove.Contains);
            AddRange(added);

            Sort();
            Selected = [.. added];

            Edited?.Invoke(removed, added);
        }

        public void Modify_Replace(string label, List<T> oldObjects, List<T> newObjects)
        {
            label = label.Replace("[S]", Math.Max(oldObjects.Count, newObjects.Count) > 1 ? "S" : "");

            oldObjects = [..oldObjects];
            newObjects = [..newObjects];

            List<ulong> nodes = GetNodeUids();

            UndoRedoManager.Add(label, () =>
            {
                Replace(newObjects, oldObjects);
                SetNodeUids(nodes);
            }, () =>
            {
                Replace(oldObjects, newObjects);
                SetNodeUids(nodes);
            });
        }

        public void Modify_Edit(string label, List<T> toModify, Action<T> action)
        {
            if (toModify.Count == 0)
                return;

            List<T> completed = [];

            foreach (T obj in toModify)
            {
                T clone = (T)obj.Clone();
                clone.Uid = obj.Uid;
                completed.Add(clone);
            }

            completed.ForEach(action);

            Modify_Replace(label, toModify, completed);
        }
        public void Modify_Edit(string label, Action<T> action) => Modify_Edit(label, _selected, action);

        public void Modify_Add(string label, List<T> toAdd) => Modify_Replace(label, [], toAdd);
        public void Modify_Add(string label, T toAdd) => Modify_Replace(label, [], [toAdd]);

        public void Modify_Remove(string label, List<T> toRemove) => Modify_Replace(label, toRemove, []);
        public void Modify_Remove(string label, T toRemove) => Modify_Replace(label, [toRemove], []);
        public void Modify_Remove(string label) => Modify_Replace(label, _selected, []);
    }
}

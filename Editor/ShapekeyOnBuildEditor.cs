using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SuiSite.Tools.Editor
{
    [CustomEditor(typeof(ShapekeyOnBuild))]
    internal sealed class ShapekeyOnBuildEditor : UnityEditor.Editor
    {
        private const string ListHeightKey = "SuiSite.ShapekeyOnBuild.ListHeight";

        /// <summary>区切りシェイプキーとみなす先頭文字。2文字以上続く(または名前全体がこれだけ)なら区切り。</summary>
        private const string SeparatorChars = "-=_*#~+.:|/\\■□◆◇●○★☆─━＝－";

        private const string Uncategorized = "(区切りなし)";

        // 登録状態の絞り込み (それぞれ独立したトグル)
        private static bool s_showRegistered;
        private static bool s_showUnregistered;
        private static bool s_nonZeroOnly;

        private SerializedProperty _rendererProp;
        private SerializedProperty _targetsProp;
        private UnityEditor.IMGUI.Controls.SearchField _searchField;
        private string _search = "";
        private Vector2 _scroll;
        private int _lastClickedRow = -1;

        // ジャンル (区切りシェイプキー) 情報。メッシュが変わったときだけ作り直す
        private Mesh _categoryMesh;
        private int _categoryShapeCount = -1;
        private readonly List<string> _categories = new List<string>();
        private int[] _categoryOf = Array.Empty<int>(); // シェイプキー → ジャンル番号 (区切り自身は -1)
        private readonly HashSet<string> _selectedCategories = new HashSet<string>();

        private struct Row
        {
            public int Shape;    // 見出し行は -1
            public int Category;
        }

        // 毎フレーム作り直す作業用データ
        private readonly List<Row> _rows = new List<Row>();
        private readonly Dictionary<string, int> _registered = new Dictionary<string, int>();

        private static GUIStyle s_rightMini;
        private static GUIStyle RightMini => s_rightMini ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };

        private void OnEnable()
        {
            _rendererProp = serializedObject.FindProperty(nameof(ShapekeyOnBuild.targetRenderer));
            _targetsProp = serializedObject.FindProperty(nameof(ShapekeyOnBuild.targets));
            _searchField = new UnityEditor.IMGUI.Controls.SearchField();
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var component = (ShapekeyOnBuild)target;

            EditorGUILayout.HelpBox(
                "シーン上ではシェイプキーを好きな値にしておき、アバターのビルド(アップロード)時だけ、チェックしたシェイプキーを指定値に戻します。",
                MessageType.Info);

            EditorGUILayout.PropertyField(_rendererProp, new GUIContent("Renderer", "未設定なら同じ GameObject の Skinned Mesh Renderer を使います"));

            var renderer = component.ResolveRenderer();
            var mesh = renderer != null ? renderer.sharedMesh : null;
            if (renderer == null)
            {
                EditorGUILayout.HelpBox("対象の Skinned Mesh Renderer を設定してください。", MessageType.Warning);
            }
            else if (mesh == null)
            {
                EditorGUILayout.HelpBox("Renderer に Mesh が設定されていません。", MessageType.Warning);
            }
            else if (mesh.blendShapeCount == 0)
            {
                EditorGUILayout.HelpBox("この Mesh にはシェイプキーがありません。", MessageType.Warning);
            }
            else
            {
                RebuildCategories(mesh);
                RebuildRegistered();
                DrawToolbar();
                RebuildRows(renderer, mesh);
                DrawList(renderer, mesh);
                DrawFooter(mesh);
            }

            DrawMissing(mesh);
            serializedObject.ApplyModifiedProperties();
        }

        // ---------------- ジャンル ----------------

        private static bool IsSeparator(string name, out string label)
        {
            label = null;
            var trimmed = name.Trim();
            var lead = 0;
            while (lead < trimmed.Length && SeparatorChars.IndexOf(trimmed[lead]) >= 0) lead++;

            // "-eye" のような1文字だけの接頭辞は区切りとみなさない
            if (lead == 0 || (lead < 2 && lead < trimmed.Length)) return false;

            label = trimmed.Trim(SeparatorChars.ToCharArray()).Trim();
            return true;
        }

        private void RebuildCategories(Mesh mesh)
        {
            if (_categoryMesh == mesh && _categoryShapeCount == mesh.blendShapeCount) return;
            _categoryMesh = mesh;
            _categoryShapeCount = mesh.blendShapeCount;
            _categories.Clear();
            _categoryOf = new int[mesh.blendShapeCount];

            var current = -1;
            for (var i = 0; i < mesh.blendShapeCount; i++)
            {
                if (IsSeparator(mesh.GetBlendShapeName(i), out var label))
                {
                    if (string.IsNullOrEmpty(label)) label = $"区切り{_categories.Count + 1}";
                    current = AddCategory(label);
                    _categoryOf[i] = -1;
                    continue;
                }

                if (current < 0) current = AddCategory(Uncategorized);
                _categoryOf[i] = current;
            }

            // メッシュが変わって存在しなくなったジャンルの選択は外す
            _selectedCategories.RemoveWhere(c => !_categories.Contains(c));
        }

        private int AddCategory(string label)
        {
            // 同名の区切りが複数あれば同じジャンルとしてまとめる
            var existing = _categories.IndexOf(label);
            if (existing >= 0) return existing;
            _categories.Add(label);
            return _categories.Count - 1;
        }

        private bool HasCategories => _categories.Count > 1 || (_categories.Count == 1 && _categories[0] != Uncategorized);

        // ---------------- データ ----------------

        private void RebuildRegistered()
        {
            _registered.Clear();
            for (var i = 0; i < _targetsProp.arraySize; i++)
            {
                var name = NameProp(i).stringValue;
                if (!string.IsNullOrEmpty(name) && !_registered.ContainsKey(name)) _registered.Add(name, i);
            }
        }

        private void RebuildRows(SkinnedMeshRenderer renderer, Mesh mesh)
        {
            _rows.Clear();
            var terms = ParseSearch(_search);
            var showHeaders = HasCategories;
            var lastCategory = -1;

            for (var i = 0; i < mesh.blendShapeCount; i++)
            {
                var category = _categoryOf[i];
                if (category < 0) continue;
                if (_selectedCategories.Count > 0 && !_selectedCategories.Contains(_categories[category])) continue;

                var name = mesh.GetBlendShapeName(i);
                if (!MatchesSearch(name, terms)) continue;

                var isRegistered = _registered.ContainsKey(name);
                if (s_showRegistered != s_showUnregistered && isRegistered != s_showRegistered) continue;
                if (s_nonZeroOnly && Mathf.Approximately(renderer.GetBlendShapeWeight(i), 0f)) continue;

                if (showHeaders && category != lastCategory)
                {
                    _rows.Add(new Row { Shape = -1, Category = category });
                    lastCategory = category;
                }

                _rows.Add(new Row { Shape = i, Category = category });
            }
        }

        private SerializedProperty NameProp(int i) =>
            _targetsProp.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(SuiSite.Tools.ResetTarget.shapekeyName));

        private SerializedProperty ValueProp(int i) =>
            _targetsProp.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(SuiSite.Tools.ResetTarget.valueOnBuild));

        private void Register(string name)
        {
            if (_registered.ContainsKey(name)) return;
            var i = _targetsProp.arraySize;
            _targetsProp.arraySize++;
            NameProp(i).stringValue = name;
            ValueProp(i).floatValue = 0f;
            _registered[name] = i;
        }

        private void Unregister(ICollection<string> names)
        {
            for (var i = _targetsProp.arraySize - 1; i >= 0; i--)
            {
                if (names.Contains(NameProp(i).stringValue)) _targetsProp.DeleteArrayElementAtIndex(i);
            }

            RebuildRegistered();
        }

        private void SetRegistered(Mesh mesh, IEnumerable<int> shapeIndices, bool register)
        {
            if (register)
            {
                foreach (var i in shapeIndices) Register(mesh.GetBlendShapeName(i));
                return;
            }

            var names = new HashSet<string>();
            foreach (var i in shapeIndices) names.Add(mesh.GetBlendShapeName(i));
            Unregister(names);
        }

        // ---------------- 検索 ----------------

        /// <summary>空白区切りで AND 検索、先頭が "-" の語は除外。大文字小文字は区別しない。</summary>
        private static List<(string word, bool exclude)> ParseSearch(string search)
        {
            var result = new List<(string, bool)>();
            if (string.IsNullOrWhiteSpace(search)) return result;
            foreach (var raw in search.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (raw.Length > 1 && raw[0] == '-') result.Add((raw.Substring(1), true));
                else if (raw != "-") result.Add((raw, false));
            }

            return result;
        }

        private static bool MatchesSearch(string name, List<(string word, bool exclude)> terms)
        {
            foreach (var (word, exclude) in terms)
            {
                var hit = name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
                if (hit == exclude) return false;
            }

            return true;
        }

        // ---------------- UI ----------------

        private void DrawToolbar()
        {
            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                s_showRegistered = GUILayout.Toggle(s_showRegistered, new GUIContent("登録", "登録済みを表示 (未登録と両方オフ/両方オンならすべて)"), EditorStyles.miniButtonLeft, GUILayout.Width(48));
                s_showUnregistered = GUILayout.Toggle(s_showUnregistered, new GUIContent("未登録", "未登録を表示 (登録と両方オフ/両方オンならすべて)"), EditorStyles.miniButtonMid, GUILayout.Width(48));
                s_nonZeroOnly = GUILayout.Toggle(s_nonZeroOnly, new GUIContent("≠0", "現在値が0以外のものだけ表示"), EditorStyles.miniButtonRight, GUILayout.Width(36));

                GUILayout.Space(8);
                DrawCategoryDropdown();
            }

            var rect = GUILayoutUtility.GetRect(0, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(true));
            var newSearch = _searchField.OnGUI(rect, _search);
            if (newSearch != _search)
            {
                _search = newSearch;
                _scroll = Vector2.zero;
                _lastClickedRow = -1;
            }
        }

        private void DrawCategoryDropdown()
        {
            using (new EditorGUI.DisabledScope(!HasCategories))
            {
                string label;
                if (!HasCategories) label = "ジャンル: 区切りなし";
                else if (_selectedCategories.Count == 0) label = "ジャンル: すべて";
                else if (_selectedCategories.Count == 1) label = "ジャンル: " + First(_selectedCategories);
                else label = $"ジャンル: {_selectedCategories.Count}件";

                var content = new GUIContent(label, "区切りシェイプキー (例: ---- Eye ----) ごとのジャンルで絞り込み。複数選択できます");
                var rect = GUILayoutUtility.GetRect(content, EditorStyles.toolbarDropDown, GUILayout.ExpandWidth(true));
                if (!EditorGUI.DropdownButton(rect, content, FocusType.Passive, EditorStyles.miniPullDown)) return;

                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("すべて表示"), _selectedCategories.Count == 0, () =>
                {
                    _selectedCategories.Clear();
                    OnFilterChanged();
                });
                menu.AddSeparator("");
                foreach (var category in _categories)
                {
                    var c = category;
                    // GenericMenu は "/" をサブメニュー扱いするので置き換える
                    menu.AddItem(new GUIContent(c.Replace('/', '∕')), _selectedCategories.Contains(c), () =>
                    {
                        if (!_selectedCategories.Remove(c)) _selectedCategories.Add(c);
                        OnFilterChanged();
                    });
                }

                menu.DropDown(rect);
            }
        }

        private void OnFilterChanged()
        {
            _scroll = Vector2.zero;
            _lastClickedRow = -1;
            Repaint();
        }

        private static string First(HashSet<string> set)
        {
            foreach (var s in set) return s;
            return "";
        }

        private void DrawList(SkinnedMeshRenderer renderer, Mesh mesh)
        {
            var rowHeight = EditorGUIUtility.singleLineHeight + 2f;
            const float valueWidth = 64f;
            const float currentWidth = 44f;

            // ヘッダ
            var header = GUILayoutUtility.GetRect(0, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(true));
            GUI.Label(new Rect(header.xMax - 14 - valueWidth - currentWidth - 4, header.y, currentWidth, header.height), "現在", RightMini);
            GUI.Label(new Rect(header.xMax - 14 - valueWidth, header.y, valueWidth, header.height), "ビルド時", RightMini);

            var maxHeight = EditorPrefs.GetFloat(ListHeightKey, 320f);
            var viewHeight = Mathf.Clamp(_rows.Count * rowHeight, rowHeight, maxHeight);
            var outer = GUILayoutUtility.GetRect(0, viewHeight, GUILayout.ExpandWidth(true));
            GUI.Box(outer, GUIContent.none, EditorStyles.helpBox);

            if (_rows.Count == 0)
            {
                GUI.Label(outer, "該当するシェイプキーがありません", EditorStyles.centeredGreyMiniLabel);
                DrawResizeHandle();
                return;
            }

            var content = new Rect(0, 0, outer.width - 16f, _rows.Count * rowHeight);
            _scroll = GUI.BeginScrollView(outer, _scroll, content, false, true);

            var first = Mathf.Max(0, Mathf.FloorToInt(_scroll.y / rowHeight));
            var last = Mathf.Min(_rows.Count, first + Mathf.CeilToInt(viewHeight / rowHeight) + 1);

            for (var row = first; row < last; row++)
            {
                var rect = new Rect(0, row * rowHeight, content.width, rowHeight);
                var shapeIndex = _rows[row].Shape;

                if (shapeIndex < 0)
                {
                    EditorGUI.DrawRect(rect, new Color(0.5f, 0.5f, 0.5f, 0.18f));
                    GUI.Label(new Rect(rect.x + 4, rect.y + 1, rect.width - 8, EditorGUIUtility.singleLineHeight), _categories[_rows[row].Category], EditorStyles.boldLabel);
                    continue;
                }

                var name = mesh.GetBlendShapeName(shapeIndex);
                var isRegistered = _registered.TryGetValue(name, out var targetIndex);

                if (isRegistered) EditorGUI.DrawRect(rect, new Color(0.3f, 0.6f, 1f, 0.15f));
                else if (row % 2 == 1) EditorGUI.DrawRect(rect, new Color(0f, 0f, 0f, 0.06f));

                var line = new Rect(rect.x + 4, rect.y + 1, rect.width - 8, EditorGUIUtility.singleLineHeight);
                var toggleRect = new Rect(line.x, line.y, line.width - valueWidth - currentWidth - 8, line.height);
                var currentRect = new Rect(toggleRect.xMax, line.y, currentWidth, line.height);
                var valueRect = new Rect(currentRect.xMax + 4, line.y, valueWidth, line.height);

                var newRegistered = EditorGUI.ToggleLeft(toggleRect, new GUIContent(name, name), isRegistered);
                if (newRegistered != isRegistered)
                {
                    if (Event.current.shift && _lastClickedRow >= 0 && _lastClickedRow < _rows.Count)
                    {
                        var shapes = new List<int>();
                        for (var r = Mathf.Min(_lastClickedRow, row); r <= Mathf.Max(_lastClickedRow, row); r++)
                        {
                            if (_rows[r].Shape >= 0) shapes.Add(_rows[r].Shape);
                        }

                        SetRegistered(mesh, shapes, newRegistered);
                    }
                    else
                    {
                        SetRegistered(mesh, new[] { shapeIndex }, newRegistered);
                    }

                    _lastClickedRow = row;
                    isRegistered = _registered.TryGetValue(name, out targetIndex);
                }

                var weight = renderer.GetBlendShapeWeight(shapeIndex);
                using (new EditorGUI.DisabledScope(Mathf.Approximately(weight, 0f)))
                {
                    GUI.Label(currentRect, weight.ToString("0.#"), RightMini);
                }

                if (isRegistered)
                {
                    var valueProp = ValueProp(targetIndex);
                    EditorGUI.BeginChangeCheck();
                    var v = EditorGUI.FloatField(valueRect, valueProp.floatValue);
                    if (EditorGUI.EndChangeCheck()) valueProp.floatValue = v;
                }
                else
                {
                    GUI.Label(valueRect, "-", EditorStyles.centeredGreyMiniLabel);
                }
            }

            GUI.EndScrollView();
            DrawResizeHandle();
        }

        private static void DrawResizeHandle()
        {
            var rect = GUILayoutUtility.GetRect(0, 6, GUILayout.ExpandWidth(true));
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeVertical);
            var id = GUIUtility.GetControlID(FocusType.Passive);
            var e = Event.current;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown when rect.Contains(e.mousePosition):
                    GUIUtility.hotControl = id;
                    e.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    EditorPrefs.SetFloat(ListHeightKey, Mathf.Clamp(EditorPrefs.GetFloat(ListHeightKey, 320f) + e.delta.y, 80f, 1200f));
                    e.Use();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    e.Use();
                    break;
                case EventType.Repaint:
                    var bar = new Rect(rect.center.x - 15, rect.center.y - 1, 30, 2);
                    EditorGUI.DrawRect(bar, new Color(0.5f, 0.5f, 0.5f, 0.6f));
                    break;
            }
        }

        private void DrawFooter(Mesh mesh)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"登録 {_registered.Count} / 全 {mesh.blendShapeCount}", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(_targetsProp.arraySize == 0))
                {
                    if (GUILayout.Button("すべてクリア", GUILayout.Width(100)) &&
                        EditorUtility.DisplayDialog("Shapekey On Build", $"{_targetsProp.arraySize} 件の登録をすべて解除しますか？", "解除", "キャンセル"))
                    {
                        _targetsProp.ClearArray();
                        RebuildRegistered();
                    }
                }
            }
        }

        /// <summary>メッシュに存在しない登録名(メッシュ差し替え等)を一覧し、削除できるようにする。</summary>
        private void DrawMissing(Mesh mesh)
        {
            if (mesh == null) return;
            var missing = new List<string>();
            for (var i = 0; i < _targetsProp.arraySize; i++)
            {
                var name = NameProp(i).stringValue;
                if (string.IsNullOrEmpty(name) || mesh.GetBlendShapeIndex(name) < 0) missing.Add(name);
            }

            if (missing.Count == 0) return;

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"メッシュに見つからない登録 ({missing.Count})", EditorStyles.boldLabel);
                foreach (var name in missing)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField(string.IsNullOrEmpty(name) ? "(空欄)" : name);
                        if (GUILayout.Button("削除", GUILayout.Width(48))) Unregister(new HashSet<string> { name });
                    }
                }

                if (GUILayout.Button("見つからない登録をすべて削除")) Unregister(new HashSet<string>(missing));
            }
        }

        // ---------------- メニュー ----------------

        [MenuItem("CONTEXT/SkinnedMeshRenderer/Add Shapekey On Build")]
        private static void AddFromContext(MenuCommand command)
        {
            var renderer = (SkinnedMeshRenderer)command.context;
            if (renderer.TryGetComponent<ShapekeyOnBuild>(out var existing))
            {
                Selection.activeObject = existing;
                return;
            }

            var component = Undo.AddComponent<ShapekeyOnBuild>(renderer.gameObject);
            component.targetRenderer = renderer;
        }
    }
}

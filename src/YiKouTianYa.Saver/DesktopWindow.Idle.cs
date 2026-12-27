#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace YiKouTianYa.Saver
{
    // DesktopWindow 的待机/启动/点击过渡/注视返回流程：动作清单读取、序列构建与一次性序列推进
    internal sealed partial class DesktopWindow
    {
        private ActionManifest _actions = new ActionManifest();
        private readonly List<List<string>> _idleActionSequences = new List<List<string>>();
        private readonly List<IdleActionDef> _idleActionDefs = new List<IdleActionDef>();
        private IdleActionDef? _currentIdleDef;
        private readonly List<string> _idleExpressionFrames = new List<string>();
        private readonly List<string> _gazeReturnSequence = new List<string>();
        private readonly List<string> _clickTransitionOut = new List<string>();
        private readonly List<string> _clickTransitionBack = new List<string>();
        private readonly List<string> _clickPoolResolved = new List<string>();
        private readonly List<string> _clickSequence = new List<string>();
        private int _clickSequenceIndex = -1;
        private string _clickMainPath = "";
        private int _gazeReturnIndex = -1;
        // 待机组首次顺序播放记录、组间洗牌袋（避免连续重复同一组）与点击池上一张记录
        private readonly HashSet<string> _idleDefPlayedOnce = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<int> _idleGroupBag = new List<int>();
        private int _lastIdleGroupIndex = -1;
        private string _lastClickClip = "";
        // 动作序列每帧的计划显示时间点（用于扣除解码/界面延迟，保证整组总时长贴合 durationMs）与伸懒腰抖动累计量
        private int _actionDueTick;
        private int _stretchJitterDebt;
        // 启动摆手逐帧指定停留（绝对路径 → 毫秒），由 actions.json timings.startupFrameHolds 提供
        private readonly Dictionary<string, int> _startupFrameHolds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private int ThinkFrameMs => _actions.Timings.ThinkFrameMs;
        private int StretchFrameMs => _actions.Timings.StretchFrameMs;
        private int StartupWaveFrameMs => _actions.Timings.StartupWaveFrameMs;
        private int StartupWaveMs => _actions.Timings.StartupWaveSingleMs;
        private int StartupDurationMs => _actions.Timings.StartupDurationMs;
        private int ClickHoldMinMs => _actions.Timings.ClickHoldMinMs;
        private int ClickHoldMaxMs => _actions.Timings.ClickHoldMaxMs;
        private int ClickTransitionMs => _actions.Timings.ClickTransitionMs;
        private int IdleExpressionMs => _actions.Timings.IdleExpressionMs;
        private int StretchHoldJitterMs => _actions.Timings.StretchHoldJitterMs;
        private int GazeMinDwellMs => _actions.Timings.GazeMinDwellMs;
        private int ClickCooldownMs => _actions.Timings.ClickCooldownMs;
        private int IdleSwitchMinMs => _actions.IdleSwitchMinSeconds * 1000;
        private int IdleSwitchMaxMs => _actions.IdleSwitchMaxSeconds * 1000;

        /// <summary>按目录顺序加载一个动作序列目录（兼容没有 actions.json 的角色包）。</summary>
        private List<string> LoadOrderedFolder(string folderName, string errorText)
        {
            var list = new List<string>();
            string dir = Path.Combine(ResolveMediaDir(), folderName);
            try
            {
                if (!Directory.Exists(dir)) return list;
                list.AddRange(Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(IsSupportedMedia)
                    .Where(IsPlanAllowedPath)
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) { Log.Error(errorText, ex); }
            return list;
        }

        private void LoadStretchSequence() => _stretchSequence.AddRange(LoadOrderedFolder("stretch_seq", "扫描伸懒腰连续帧目录失败"));
        private void LoadThinkSequence() => _thinkSequence.AddRange(LoadOrderedFolder("think_seq", "扫描托腮连续帧目录失败"));

        private void LoadWaveSequence()
        {
            _startupWaveSequence.AddRange(LoadOrderedFolder("wave_seq", "扫描摆手连续帧目录失败"));
            if (_startupWaveSequence.Count > 0) return;
            // 兼容只有单张招手素材的角色
            foreach (string p in _reactionClips)
            {
                string name = Path.GetFileNameWithoutExtension(p).ToLowerInvariant();
                if (name.Contains("wave") || name.Contains("招手")) { _startupWaveSequence.Add(p); break; }
            }
        }

        private static bool ContainsPath(List<string> list, string path)
        {
            foreach (string p in list)
            {
                if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private bool IsStartupWaveFrame(string path) => ContainsPath(_startupWaveSequence, path);
        private bool IsStretchFrame(string path) => ContainsPath(_stretchSequence, path);
        private bool IsThinkFrame(string path) => ContainsPath(_thinkSequence, path);
        private bool IsClickMainClip(string path)
            => _clickMainPath.Length > 0 && string.Equals(path, _clickMainPath, StringComparison.OrdinalIgnoreCase);
        private bool IsIdleExpressionFrame(string path) => ContainsPath(_idleExpressionFrames, path);

        /// <summary>构建动作表：优先读取 actions.json；没有清单时按目录扫描回退。</summary>
        private void BuildIdleActionSequence()
        {
            InvalidateUnifiedFollowTable();
            _idleActionSequence.Clear();
            _idleActionSequences.Clear();
            _idleActionDefs.Clear();
            _currentIdleDef = null;
            _idleExpressionFrames.Clear();
            _gazeReturnSequence.Clear();
            _clickTransitionOut.Clear();
            _clickTransitionBack.Clear();
            _clickPoolResolved.Clear();
            _idleDefPlayedOnce.Clear();
            _idleGroupBag.Clear();
            _lastIdleGroupIndex = -1;
            _lastClickClip = "";
            _actionDueTick = 0;
            _stretchJitterDebt = 0;
            _startupFrameHolds.Clear();
            _thinkStaticPath = "";

            if (_actions.Exists && (_actions.Startup.Count > 0 || _actions.IdleActions.Count > 0 || _actions.IdleAction.Count > 0))
            {
                _thinkStaticPath = _actions.Resolve(_actions.IdleStatic);
                if (_thinkStaticPath.Length > 0 && (!File.Exists(_thinkStaticPath) || !IsPlanAllowedPath(_thinkStaticPath))) _thinkStaticPath = "";
                if (_thinkStaticPath.Length == 0) _thinkStaticPath = _thinkSequence.FirstOrDefault(IsPlanAllowedPath) ?? "";
                _startupWaveSequence.Clear();
                if (_actions.StartupDisabled)
                {
                    Log.Info(ScreenTag() + " 启动摆手已停用，跳过启动动作");
                }
                else
                {
                    _startupWaveSequence.AddRange(_actions.ResolveList(_actions.Startup).Where(IsPlanAllowedPath));
                    foreach (var holdPair in _actions.ResolveStartupFrameHolds())
                    {
                        if (IsPlanAllowedPath(holdPair.Key)) _startupFrameHolds[holdPair.Key] = holdPair.Value;
                    }
                }
                foreach (var def in _actions.ResolveIdleActions())
                {
                    if (def.Frames.Count == 0) continue;
                    if (def.Disabled)
                    {
                        Log.Info(ScreenTag() + " 动作组已停用，跳过 name=" + (def.Name.Length > 0 ? def.Name : "(未命名)"));
                        continue;
                    }
                    // 套餐过滤：动作组必须整组帧都在套餐内，否则整组跳过，避免缺帧跳动作
                    var blocked = def.Frames.Where(f => !IsPlanAllowedPath(f)).ToList();
                    if (blocked.Count > 0)
                    {
                        Log.Info(ScreenTag() + " 套餐 " + PlanCatalog.DisplayName(_planKey) + " 跳过动作组 name="
                            + (def.Name.Length > 0 ? def.Name : "(未命名)") + " 套餐外帧="
                            + string.Join("/", blocked.Select(Path.GetFileName)));
                        continue;
                    }
                    if (def.Background.Length > 0 && !IsPlanAllowedPath(def.Background)) def.Background = "";
                    for (int pi = def.RandomPools.Count - 1; pi >= 0; pi--)
                    {
                        var pool = def.RandomPools[pi].Where(IsPlanAllowedPath).ToList();
                        if (pool.Count > 1) def.RandomPools[pi] = pool;
                        else def.RandomPools.RemoveAt(pi);
                    }
                    if (def.FrameHolds.Count > 0)
                    {
                        foreach (string key in def.FrameHolds.Keys.Where(k => !IsPlanAllowedPath(k)).ToList())
                            def.FrameHolds.Remove(key);
                    }
                    // 配置了 next 接续的动作组不强制追加静态主画面，留待下一组衔接；托腮环视作为手动跟随动作不在轮播内
                    if (def.Next.Length == 0 && !string.Equals(def.Name, ThinkCircleActionName, StringComparison.Ordinal)
                        && _thinkStaticPath.Length > 0 && !ContainsPath(def.Frames, _thinkStaticPath)) def.Frames.Add(_thinkStaticPath);
                    ValidateIdleDefOrder(def);
                    _idleActionDefs.Add(def);
                    _idleActionSequences.Add(new List<string>(def.Frames));
                    Log.Info(ScreenTag() + " 待机动作组 name=" + (def.Name.Length > 0 ? def.Name : "(未命名)")
                        + " 帧=" + def.Frames.Count + " 帧间隔=" + def.FrameMs + "ms"
                        + " 目标时长=" + (def.DurationMs > 0 ? def.DurationMs + "ms" : "无")
                        + " 接续=" + (def.Next.Length > 0 ? def.Next : "无")
                        + " 手动触发=" + (def.ManualOnly ? "是" : "否")
                        + " 背景=" + (def.Background.Length > 0 ? Path.GetFileName(def.Background) : "无")
                        + " 随机池=" + (def.RandomPools.Count == 0 ? "无" : string.Join("/", def.RandomPools.Select(p => p.Count + "帧")))
                        + " 指定停留=" + (def.FrameHolds.Count == 0 ? "无" :
                            string.Join(",", def.FrameHolds.Select(kv => Path.GetFileName(kv.Key) + ":" + kv.Value + "ms"))));
                }
                if (_idleActionSequences.Count == 0)
                {
                    var single = _actions.ResolveList(_actions.IdleAction).Where(IsPlanAllowedPath).ToList();
                    if (single.Count > 0)
                    {
                        if (_thinkStaticPath.Length > 0 && !ContainsPath(single, _thinkStaticPath)) single.Add(_thinkStaticPath);
                        _idleActionSequences.Add(single);
                    }
                }
                if (_idleActionSequences.Count > 0) _idleActionSequence.AddRange(_idleActionSequences[0]);
                _idleExpressionFrames.AddRange(_actions.ResolveList(_actions.IdleExpressionFrames).Where(IsPlanAllowedPath));
                _gazeReturnSequence.AddRange(_actions.ResolveList(_actions.GazeReturn).Where(IsPlanAllowedPath));
                _clickTransitionOut.AddRange(_actions.ResolveList(_actions.ClickTransitionOut).Where(IsPlanAllowedPath));
                _clickTransitionBack.AddRange(_actions.ResolveList(_actions.ClickTransitionBack).Where(IsPlanAllowedPath));
                _clickPoolResolved.AddRange(_actions.ResolveList(_actions.ClickPool).Where(IsPlanAllowedPath));
                return;
            }

            // 无 actions.json：按目录扫描，末尾停在托腮主画面
            int staticIdx = -1;
            for (int i = 0; i < _thinkSequence.Count; i++)
            {
                if (Path.GetFileNameWithoutExtension(_thinkSequence[i]).Contains("主画面"))
                {
                    staticIdx = i;
                    _thinkStaticPath = _thinkSequence[i];
                    break;
                }
            }
            if (staticIdx < 0 && _thinkSequence.Count > 0)
            {
                staticIdx = 0;
                _thinkStaticPath = _thinkSequence[0];
            }
            _idleActionSequence.AddRange(_stretchSequence);
            for (int i = 0; i <= staticIdx && i < _thinkSequence.Count; i++) _idleActionSequence.Add(_thinkSequence[i]);
            if (_idleActionSequence.Count > 0) _idleActionSequences.Add(new List<string>(_idleActionSequence));
            if (_startupWaveSequence.Count > 0)
            {
                for (int i = 0; i < staticIdx && i < _thinkSequence.Count; i++) _startupWaveSequence.Add(_thinkSequence[i]);
            }
        }

        private const int IdleActionLoopPauseMs = 1200;

        /// <summary>待机动作轮播：静态主画面短暂停留后自动接下一组托腮/待机动作，不再等待分钟级随机间隔。</summary>
        private void ScheduleIdleActionLoop()
        {
            _idleSwitchTimer.Stop();
            if (_idleActionSequences.Count == 0 && _idleActionSequence.Count == 0) return;
            _idleSwitchTimer.Interval = TimeSpan.FromMilliseconds(IdleActionLoopPauseMs);
            _idleSwitchTimer.Start();
        }

        /// <summary>待机随机切换触发：组间洗牌袋选组；组内首次按帧号顺序，后续按 randomPools 随机重排。</summary>
        private void TriggerRandomIdleAction()
        {
            if (IsRestActionInProgress) return;
            string modeText = "";
            if (_idleActionSequences.Count > 0)
            {
                int idx = PickNextIdleGroup();
                if (idx < 0) return;
                var pickedDef = idx < _idleActionDefs.Count ? _idleActionDefs[idx] : null;
                if (pickedDef != null && string.Equals(pickedDef.Name, ActionNames.SoloListen, StringComparison.Ordinal)
                    && TryStartSoloListenFromRandomAction())
                {
                    // 「单人听歌」是随机待机动作：与托腮、待机组合、伸懒腰一起轮播；选中后完整播放整首音乐（双声道轻微漏音），播完回待机
                    Log.Info(ScreenTag() + " 待机随机切换：选中随机动作「单人听歌」");
                    return;
                }
                _idleActionSequence.Clear();
                _idleActionSequence.AddRange(_idleActionSequences[idx]);
                _currentIdleDef = pickedDef;
                if (_currentIdleDef != null && _currentIdleDef.RandomPools.Count > 0)
                {
                    string key = idx.ToString();
                    bool firstRun = !_idleDefPlayedOnce.Contains(key);
                    if (firstRun)
                    {
                        _idleDefPlayedOnce.Add(key);
                        modeText = " 首次按帧号顺序";
                    }
                    else
                    {
                        ShuffleIdleRandomPools(_idleActionSequence, _currentIdleDef);
                        modeText = " 组内随机";
                    }
                }
            }
            if (_idleActionSequence.Count == 0) return;
            string defName = _currentIdleDef != null && _currentIdleDef.Name.Length > 0 ? _currentIdleDef.Name + " " : "";
            Log.Info(ScreenTag() + " 待机随机切换：" + defName + Path.GetFileName(_idleActionSequence[0]) + " 起 " + _idleActionSequence.Count + " 帧" + modeText);
            _stretchJitterDebt = 0;
            _actionDueTick = 0;
            _pendingIdleAction = true;
            _idleActionIndex = -1;
            PlayNextIdle();
        }

        /// <summary>按名称直接触发指定待机动作组（如离开桌面图标后播放「托腮」动作而不是静止主画面）。</summary>
        private bool TriggerNamedIdleAction(string name)
        {
            int idx = -1;
            for (int i = 0; i < _idleActionDefs.Count; i++)
            {
                if (string.Equals(_idleActionDefs[i].Name, name, StringComparison.Ordinal)) { idx = i; break; }
            }
            if (idx < 0 || idx >= _idleActionSequences.Count) return false;
            var def = _idleActionDefs[idx];
            if (def.Frames.Count == 0) return false;
            _idleActionSequence.Clear();
            _idleActionSequence.AddRange(_idleActionSequences[idx]);
            _currentIdleDef = def;
            string modeText = "";
            if (def.RandomPools.Count > 0)
            {
                string key = "named:" + idx;
                if (!_idleDefPlayedOnce.Contains(key)) _idleDefPlayedOnce.Add(key);
                else { ShuffleIdleRandomPools(_idleActionSequence, def); modeText = " 组内随机"; }
            }
            _stretchJitterDebt = 0;
            _actionDueTick = 0;
            _pendingIdleAction = true;
            _idleActionIndex = -1;
            _imageTimer.Stop();
            Log.Info(ScreenTag() + " 指定动作：" + name + " " + Path.GetFileName(_idleActionSequence[0])
                + " 起 " + _idleActionSequence.Count + " 帧" + modeText);
            PlayNextIdle();
            return true;
        }

        /// <summary>组间随机：使用洗牌袋，每轮每组各出现一次且避免与上一组连续相同。</summary>
        private int PickNextIdleGroup()
        {
            var eligible = new List<int>();
            for (int i = 0; i < _idleActionSequences.Count; i++)
            {
                if (i < _idleActionDefs.Count && _idleActionDefs[i].ManualOnly) continue;
                eligible.Add(i);
            }
            if (eligible.Count == 0) return -1;
            if (eligible.Count == 1) return eligible[0];
            if (_idleGroupBag.Count == 0)
            {
                _idleGroupBag.AddRange(eligible);
                for (int i = _idleGroupBag.Count - 1; i > 0; i--)
                {
                    int j = RandomInt(0, i + 1);
                    int tmp = _idleGroupBag[i];
                    _idleGroupBag[i] = _idleGroupBag[j];
                    _idleGroupBag[j] = tmp;
                }
                if (_lastIdleGroupIndex >= 0 && _idleGroupBag[0] == _lastIdleGroupIndex)
                {
                    int swapIdx = RandomInt(1, _idleGroupBag.Count);
                    int tmp = _idleGroupBag[0];
                    _idleGroupBag[0] = _idleGroupBag[swapIdx];
                    _idleGroupBag[swapIdx] = tmp;
                }
            }
            int idx = _idleGroupBag[0];
            _idleGroupBag.RemoveAt(0);
            _lastIdleGroupIndex = idx;
            return idx;
        }

        /// <summary>组内随机：只重排 randomPools 内的表情/姿态帧，固定过渡骨架和起止位置不变。</summary>
        private void ShuffleIdleRandomPools(List<string> sequence, IdleActionDef def)
        {
            foreach (var pool in def.RandomPools)
            {
                var poolSet = new HashSet<string>(pool, StringComparer.OrdinalIgnoreCase);
                var positions = new List<int>();
                for (int i = 0; i < sequence.Count; i++)
                {
                    if (poolSet.Contains(sequence[i])) positions.Add(i);
                }
                if (positions.Count <= 1) continue;
                var shuffled = new List<string>(pool);
                for (int i = shuffled.Count - 1; i > 0; i--)
                {
                    int j = RandomInt(0, i + 1);
                    string tmp = shuffled[i];
                    shuffled[i] = shuffled[j];
                    shuffled[j] = tmp;
                }
                int mapCount = Math.Min(positions.Count, shuffled.Count);
                for (int i = 0; i < mapCount; i++) sequence[positions[i]] = shuffled[i];
            }
        }

        /// <summary>从文件名中提取帧号（两位数字段）；用于校验组内同目录帧顺序是否递增。</summary>
        private static int ExtractFrameNumber(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            foreach (string part in name.Split('_'))
            {
                if (part.Length == 2 && char.IsDigit(part[0]) && char.IsDigit(part[1]))
                    return int.Parse(part);
            }
            return -1;
        }

        /// <summary>校验动作组相邻同目录帧的帧号是否递增；不擅自改顺序，只写警告日志。</summary>
        private void ValidateIdleDefOrder(IdleActionDef def)
        {
            string prevDir = "";
            int prevNum = -1;
            string prevName = "";
            foreach (string p in def.Frames)
            {
                string dir = Path.GetDirectoryName(p) ?? "";
                int num = ExtractFrameNumber(p);
                if (num >= 0 && string.Equals(dir, prevDir, StringComparison.OrdinalIgnoreCase) && prevNum > num)
                {
                    Log.Info(ScreenTag() + " [警告] 动作组顺序异常 name=" + def.Name + " " + prevName + "(" + prevNum + ") → " + Path.GetFileName(p) + "(" + num + ")");
                }
                if (num >= 0) { prevDir = dir; prevNum = num; prevName = Path.GetFileName(p); }
            }
        }

        /// <summary>注视结束回待机：优先播放「伸懒腰」动作组（伸懒腰→托腮主画面），没有该组时返回 false 交给旧过渡逻辑。</summary>
        private bool StartGazeReturnStretch()
        {
            var def = _idleActionDefs.FirstOrDefault(d => string.Equals(d.Name, ActionNames.Stretch, StringComparison.Ordinal));
            if (def == null || def.Frames.Count == 0) return false;
            _idleActionSequence.Clear();
            _idleActionSequence.AddRange(def.Frames);
            _currentIdleDef = def;
            _gazeReturnIndex = -1;
            _stretchJitterDebt = 0;
            _actionDueTick = 0;
            _pendingIdleAction = true;
            _idleActionIndex = -1;
            Log.Info(ScreenTag() + " 注视结束→伸懒腰→托腮 " + Path.GetFileName(_idleActionSequence[0]) + " 起 " + _idleActionSequence.Count + " 帧");
            PlayNextIdle();
            return true;
        }

        private bool IsIdleStaticFrame(string path)
            => _thinkStaticPath.Length > 0 && string.Equals(path, _thinkStaticPath, StringComparison.OrdinalIgnoreCase);

        /// <summary>当前是否正在播放一次性动作序列（启动摆手、待机动作组、注视返回的伸懒腰）：期间不允许注视插入。</summary>
        private bool IsIdleActionInProgress
            => _activeKind == MediaKind.Idle && (_pendingStartupWave || _pendingIdleAction) && !IsIdleStaticFrame(_activeClipPath);

        /// <summary>每帧名义停留权重：显式 frameHolds > 组 frameMs > 镜头类型默认时长。</summary>
        private int IdleDefNominalWeight(IdleActionDef def, string frame)
        {
            if (def.FrameHolds.TryGetValue(frame, out int fixedHold) && fixedHold > 0) return fixedHold;
            if (def.FrameMs > 0) return def.FrameMs;
            if (IsStretchFrame(frame)) return StretchFrameMs;
            if (IsIdleExpressionFrame(frame)) return IdleExpressionMs;
            if (IsThinkFrame(frame)) return ThinkFrameMs;
            return ThinkFrameMs;
        }

        /// <summary>
        /// 当前待机动作组的逐帧停留：与设置页时间轴共用 ActionTimeline 解析（显式 frameHolds 优先，其余按权重分摊 durationMs）。
        /// 伸懒腰在整组没有手动指定 frameHolds 时保留 ±jitter 节奏浮动，手动调过时间轴则严格按设定值播放。
        /// </summary>
        private bool TryGetIdleDefHold(string clipPath, out int holdMs)
        {
            holdMs = 0;
            var def = _currentIdleDef;
            if (def == null || !ContainsPath(def.Frames, clipPath)) return false;
            if (IsIdleStaticFrame(clipPath)) return false;

            var timelineFrames = ActionTimeline.TimelineFrames(def.Frames, _thinkStaticPath);
            var resolved = ActionTimeline.Resolve(timelineFrames, def.FrameHolds, def.DurationMs, def.FrameMs,
                f => IdleDefNominalWeight(def, f));
            ActionTimelineFrame? hit = null;
            foreach (var item in resolved)
            {
                if (string.Equals(item.Path, clipPath, StringComparison.OrdinalIgnoreCase)) { hit = item; break; }
            }
            if (hit == null) return false;

            double hold = hit.HoldMs;
            if (StretchHoldJitterMs > 0 && def.FrameHolds.Count == 0 && IsStretchFrame(clipPath))
            {
                int frameIdx = -1;
                for (int i = 0; i < def.Frames.Count; i++)
                {
                    if (string.Equals(def.Frames[i], clipPath, StringComparison.OrdinalIgnoreCase)) { frameIdx = i; break; }
                }
                bool isLastStretch = true;
                for (int i = frameIdx + 1; i < def.Frames.Count; i++)
                {
                    if (IsStretchFrame(def.Frames[i])) { isLastStretch = false; break; }
                }
                if (isLastStretch)
                {
                    hold -= _stretchJitterDebt;
                    _stretchJitterDebt = 0;
                }
                else
                {
                    int jitter = RandomInt(-StretchHoldJitterMs, StretchHoldJitterMs + 1);
                    hold += jitter;
                    _stretchJitterDebt += jitter;
                }
            }
            holdMs = Math.Max(ActionTimeline.MinHoldMs, (int)Math.Round(hold));
            return true;
        }

        /// <summary>启动摆手逐帧停留：与设置页共用 ActionTimeline（显式 startupFrameHolds 优先，其余帧均分剩余时长）。</summary>
        private bool TryGetStartupHold(string clipPath, out int holdMs)
        {
            holdMs = 0;
            if (_startupWaveSequence.Count <= 1) return false;
            if (StartupDurationMs <= 0 && _startupFrameHolds.Count == 0) return false;
            var resolved = ActionTimeline.Resolve(_startupWaveSequence, _startupFrameHolds, StartupDurationMs,
                StartupWaveFrameMs, f => StartupWaveFrameMs);
            foreach (var item in resolved)
            {
                if (string.Equals(item.Path, clipPath, StringComparison.OrdinalIgnoreCase))
                {
                    holdMs = item.HoldMs;
                    return true;
                }
            }
            return false;
        }

        /// <summary>提前在后台解码动作序列的后续帧，避免切帧时现场解码把每帧停留时间拉长。</summary>
        private void PrefetchNextIdleFrames()
        {
            // 主画面是所有动作序列的收尾帧，始终保持热缓存，避免动作结束前现场解码拖长尾帧
            if (_thinkStaticPath.Length > 0 && !IsVideoFile(_thinkStaticPath)) ImageCache.Prefetch(_thinkStaticPath);
            if (_pendingStartupWave && _startupWaveIndex >= 0 && _startupWaveIndex < _startupWaveSequence.Count)
                PrefetchSequenceFrames(_startupWaveSequence, _startupWaveIndex, 2);
            if (_pendingIdleAction && _idleActionIndex >= 0 && _idleActionIndex < _idleActionSequence.Count)
            {
                int ahead = _currentIdleDef != null && string.Equals(_currentIdleDef.Name, ThinkCircleActionName, StringComparison.Ordinal)
                    ? 4 : 2;
                PrefetchSequenceFrames(_idleActionSequence, _idleActionIndex, ahead);
            }
            if (_gazeReturnIndex >= 0 && _gazeReturnIndex < _gazeReturnSequence.Count)
                PrefetchSequenceFrames(_gazeReturnSequence, _gazeReturnIndex, 2);
            if (_clickSequenceIndex >= 0 && _clickSequenceIndex < _clickSequence.Count)
                PrefetchSequenceFrames(_clickSequence, _clickSequenceIndex, 2);
        }

        private static void PrefetchSequenceFrames(List<string> sequence, int currentIndex, int ahead)
        {
            for (int i = currentIndex + 1; i <= currentIndex + ahead && i < sequence.Count; i++)
            {
                string p = sequence[i];
                if (IsVideoFile(p)) continue;
                ImageCache.Prefetch(p);
            }
        }

        private void PlayNextIdle()
        {
            if (_disposed) return;
            if (_loadingLayer >= 0) return;
            // 启动摆手连续动作（含过渡到托腮），结束后落到静止主画面
            if (_pendingStartupWave && _startupWaveSequence.Count > 0)
            {
                _startupWaveIndex++;
                if (_startupWaveIndex >= 0 && _startupWaveIndex < _startupWaveSequence.Count)
                {
                    _startupWavePlaying = true;
                    StartItem(_startupWaveSequence[_startupWaveIndex], MediaKind.Idle);
                    return;
                }
                _pendingStartupWave = false;
                _startupWaveIndex = -1;
                _startupWavePlaying = false;
            }
            // 待机动作组一次性序列
            if (_pendingIdleAction && _idleActionSequence.Count > 0)
            {
                _idleActionIndex++;
                if (_idleActionIndex >= 0 && _idleActionIndex < _idleActionSequence.Count)
                {
                    // 休息动作的懒腰最后一帧播完：下一帧原本是静态待机主画面，这里直接进入一起听歌
                    if (IsRestActionInProgress && _currentIdleDef != null
                        && string.Equals(_currentIdleDef.Name, ActionNames.Rest, StringComparison.Ordinal)
                        && IsIdleStaticFrame(_idleActionSequence[_idleActionIndex])
                        && TryStartTogetherListenAfterRest())
                        return;
                    StartItem(_idleActionSequence[_idleActionIndex], MediaKind.Idle);
                    return;
                }
                var finishedDef = _currentIdleDef;
                _pendingIdleAction = false;
                _idleActionIndex = -1;
                // 配置 next 的动作组播完后自动接续下一组（如 伸懒腰 → 托腮）
                if (finishedDef != null && finishedDef.Next.Length > 0)
                {
                    var nextDef = _idleActionDefs.FirstOrDefault(d => string.Equals(d.Name, finishedDef.Next, StringComparison.Ordinal));
                    if (nextDef != null && nextDef.Frames.Count > 0 && !string.Equals(nextDef.Name, finishedDef.Name, StringComparison.Ordinal))
                    {
                        _idleActionSequence.Clear();
                        _idleActionSequence.AddRange(nextDef.Frames);
                        _currentIdleDef = nextDef;
                        _idleActionIndex = -1;
                        _pendingIdleAction = true;
                        _stretchJitterDebt = 0;
                        _actionDueTick = 0;
                        Log.Info(ScreenTag() + " 动作衔接：" + finishedDef.Name + " → " + nextDef.Name
                            + " " + Path.GetFileName(nextDef.Frames[0]) + " 起 " + nextDef.Frames.Count + " 帧");
                        PlayNextIdle();
                        return;
                    }
                }
            }
            // 注视结束回待机的过渡帧（抬起手→轻托→静止主画面）
            if (_gazeReturnIndex >= 0 && _gazeReturnSequence.Count > 0)
            {
                _gazeReturnIndex++;
                if (_gazeReturnIndex < _gazeReturnSequence.Count)
                {
                    StartItem(_gazeReturnSequence[_gazeReturnIndex], MediaKind.Idle);
                    return;
                }
                _gazeReturnIndex = -1;
            }
            // 默认待机：静止显示托腮主画面，不循环切图
            if (_thinkStaticPath.Length > 0)
            {
                StartItem(_thinkStaticPath, MediaKind.Idle);
                return;
            }
            if (_playlist.Count == 0) return;
            _imageTimer.Stop();
            int idx = NextIdleIndex();
            if (idx < 0) return;
            _currentIdleIndex = idx;
            StartItem(_playlist[idx], MediaKind.Idle);
        }

        /// <summary>点击动作一次性序列：托腮→手放下(过渡) → 点击动作 → 抬手→轻托(回托腮) → 静止主画面。</summary>
        private void StartClickSequence(string mainClip)
        {
            _clickSequence.Clear();
            _clickSequence.AddRange(_clickTransitionOut);
            _clickMainPath = mainClip;
            _clickSequence.Add(mainClip);
            _clickSequence.AddRange(_clickTransitionBack);
            _clickSequenceIndex = -1;
            _idleSwitchTimer.Stop();
            PlayNextClick();
        }

        private void PlayNextClick()
        {
            if (_disposed) return;
            if (_loadingLayer >= 0) return;
            _clickSequenceIndex++;
            if (_clickSequence.Count == 0 || _clickSequenceIndex >= _clickSequence.Count)
            {
                _clickSequence.Clear();
                _clickSequenceIndex = -1;
                _clickMainPath = "";
                // 点击动作结束回到托腮；清空注视状态，下一次鼠标移动可重新触发注视
                ResetGazeState();
                _currentIdleDef = null;
                SetBackdrop("");
                PlayNextIdle();
                return;
            }
            StartItem(_clickSequence[_clickSequenceIndex], MediaKind.ClickReaction);
        }

        private void AbortClickSequence()
        {
            _clickSequence.Clear();
            _clickSequenceIndex = -1;
            _clickMainPath = "";
            ResetGazeState();
            PlayNextIdle();
        }
    }
}

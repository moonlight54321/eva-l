using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EvaPlay {
    // Evidence from one foreground Isaac session. No game text is ever echoed.
    internal sealed class IsaacEvents {
        const string Info = "[INFO] - ";
        static readonly Regex Level = new Regex(@"^Level::Init m_Stage ([1-9]|1[0-5]), m_(?:StageType|AltStage) [0-9]{1,2} Seed [0-9]{1,10}\z");
        const string Item = @"([1-9][0-9]{0,4}) \([^\r\n]{0,150}\) ";
        const string Primary = @" player 0 \([^()\r\n]{0,80}\)";
        static readonly Regex AddLine = new Regex("^Adding collectible " + Item + "to" + Primary + @"(?: from pool [^\r\n]{1,100})?\z");
        static readonly Regex RemoveLine = new Regex("^Removing collectible " + Item + "from" + Primary + @"\z");
        static readonly Dictionary<int,string> Names = new Dictionary<int,string> {
            {108,"圣饼"},{139,"妈妈的钱包"},{198,"盒子"},{233,"小小星球"},{330,"豆奶"},{732,"妈妈的戒指"}
        };
        static int Number(Match m) { return int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture); }
        public int Stage {get; private set;}
        public int LastItem {get; private set;}
        public void Reset() { Stage = LastItem = 0; }

        public void Add(string line) {
            if(string.IsNullOrEmpty(line) || line.Length > 512 || !line.StartsWith(Info,StringComparison.Ordinal)) return;
            string s = line.Substring(Info.Length).TrimEnd('\r');
            if(s.IndexOfAny(new[]{'\n','\r','\0'}) >= 0) return;
            if(s.StartsWith("RNG Start Seed:",StringComparison.Ordinal) || s.StartsWith("Game Over.",StringComparison.Ordinal) ||
               s == "Game Over" || s == "Menu Game Init" || s == "Menu Character Init" || s == "Game Exit" ||
               s == "Returning to main menu" || s == "Game End" || s == "Game Start" || s == "Shutdown") {
                Reset();
                return;
            }
            if(s.StartsWith("Level::Init ",StringComparison.Ordinal)) {
                Reset();
                Match level = Level.Match(s);
                if(level.Success) Stage = Number(level);
                return;
            }
            Match add = AddLine.Match(s);
            if(add.Success) { LastItem = Number(add); return; }
            Match remove = RemoveLine.Match(s);
            if(remove.Success && LastItem == Number(remove)) LastItem = 0;
        }

        public string Summary() {
            string stage = Stage > 0 ? "关卡编号" + Stage.ToString(CultureInfo.InvariantCulture) : "";
            if(LastItem == 0) return stage;
            string name;
            string item = LastItem.ToString(CultureInfo.InvariantCulture);
            if(Names.TryGetValue(LastItem,out name)) item += "（" + name + "）";
            // Starting loadouts, transformations and pickups can produce the same line.
            return stage + (stage.Length > 0 ? "，" : "") + "主玩家最近加入道具" + item;
        }
    }
}
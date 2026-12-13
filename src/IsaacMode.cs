using System;
using System.Threading.Tasks;

namespace EvaPlay {
internal sealed partial class Companion {
    IsaacWatch isaac;
    bool checkingGame;
    long nextGamePoll, lastGamePoll, nextGameBubble;
    string atVoiceStart="";
    bool justConnected;
    int previousItem;

    void IsaacMode(bool on){
        isaac=on ? new IsaacWatch() : null;
        lastGamePoll=nextGamePoll=nextGameBubble=0;
        justConnected=true;previousItem=0;atVoiceStart="";
        if(!on)Show("以撒陪玩已关闭",2400);
        else Show("以撒陪玩已开\n只读前台游戏日志",4000);
    }
    void IsaacAtStart(){
        atVoiceStart=isaac!=null && !checkingGame && Now-lastGamePoll<=1350 && isaac.InFront
            ? isaac.Summary??"" : "";
    }
    string WithIsaac(string text){
        string note=atVoiceStart;
        atVoiceStart="";
        if(isaac==null || !isaac.InFront)return text;
        return IsaacTail.Join(text,note);
    }
    async void PollGame(long now){
        if(isaac==null || checkingGame || paused || closing || now<nextGamePoll)return;
        checkingGame=true;
        nextGamePoll=now+600;
        var check=isaac;
        try {
            await Task.Run((Action)check.Update);
            if(isaac!=check || paused || closing)return;
            lastGamePoll=Now;
            if(!check.InFront){justConnected=true;previousItem=0;atVoiceStart="";return;}
            var item=check.LastItem;
            bool first=justConnected;
            bool changed=item!=0 && item!=previousItem;
            justConnected=false;previousItem=item;
            if((!first && !changed) || now<nextGameBubble || now<bubbleUntil ||
                IsBusy() || chat.Busy || replies.Pending)return;
            // A tiny local reaction, never a simulated user message or a spoken interruption.
            string label=first ? "我陪你玩这局～" :
                item==330 ? "诶，早餐的豆奶！" :
                item==233 ? "小小星球！又能观星了～" :
                check.Summary.Replace("主玩家最近加入道具","道具 ");
            if(!string.IsNullOrEmpty(label)){Show(Brief(label),2900);Act(3,1000);nextGameBubble=now+8500;}
        } catch {if(isaac==check)atVoiceStart="";}
        finally {checkingGame=false;}
    }
}
}
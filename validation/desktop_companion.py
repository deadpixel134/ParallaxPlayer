"""Exercise the shipping PC UI using only the test process's HWNDs and UIA providers.
Requires Python, pywin32, pywinauto, numpy, Pillow and opencv-python.
"""
import argparse
import ctypes
import hashlib
import importlib.util
import json
import math
import os
import subprocess
import tempfile
import time
from pathlib import Path

import cv2
import numpy as np
import win32con as wc
import win32gui as win
import win32process
from pywinauto.application import Application
from PIL import Image

from make_library_fixture import make_library

HERE = Path(__file__).parent
capture_spec = importlib.util.spec_from_file_location("owned_capture", HERE / "competitors/capture-test-window.py")
owned = importlib.util.module_from_spec(capture_spec)
capture_spec.loader.exec_module(owned)


def until(get, reason, timeout=15):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        result = get()
        if result:
            return result
        time.sleep(.08)
    raise AssertionError(reason)


def windows(pid):
    result = []
    def visit(hwnd, _):
        if win32process.GetWindowThreadProcessId(hwnd)[1] == pid:
            result.append(hwnd)
    win.EnumWindows(visit, None)
    return result


def charts(folder):
    folder.mkdir()
    left = np.full((320,320,3), (30,35,205), np.uint8)
    right = np.full_like(left, (205,35,30))
    for frame in (left,right):
        frame[:,189:195] = (30,225,35)  # u=.6
        frame[126:130,:] = (215,215,215)
    for name, frame in {
        "Flat_2D":cv2.resize(left,(640,320)), "VR180_SBS":np.hstack([left,right]),
        "VR180_TB":np.vstack([left,right]), "VR180_RL":np.hstack([left,right]),
        "VR360_SBS":np.hstack([left,right]), "Fisheye180_SBS":np.hstack([left,right]),
        "Fisheye360_SBS":np.hstack([left,right])
    }.items():
        writer = cv2.VideoWriter(str(folder/(name+".mp4")),cv2.VideoWriter_fourcc(*"mp4v"),12,
                                 (frame.shape[1],frame.shape[0]))
        assert writer.isOpened()
        for _ in range(180):
            writer.write(frame)
        writer.release()


class Player:
    def __init__(self, exe, work, index):
        self.log = work/f"session-{index}.jsonl"
        self.proc = subprocess.Popen([str(exe),"--profile",str(work/"profile"),"--log",str(self.log),"--loop"])
        self.hwnd = until(lambda: next((h for h in windows(self.proc.pid)
            if win.GetWindowText(h)=="Parallax Player · PC" and win.IsWindowVisible(h)),0),"PC window",30)
        self.app=Application(backend="uia").connect(process=self.proc.pid)
        self.form=self.app.window(handle=self.hwnd)
        self.nodes={}
        self.owned(self.hwnd)

    def owned(self, hwnd):
        assert win32process.GetWindowThreadProcessId(hwnd)[1]==self.proc.pid
        return hwnd

    def node(self, name, kind):
        key=name,kind
        if key not in self.nodes:
            self.nodes[key]=self.form.child_window(title=name,control_type=kind).wrapper_object()
        return self.nodes[key]

    def button(self, name):
        btn=self.node(name,"Button")
        if btn.handle:
            win.PostMessage(self.owned(btn.handle),wc.BM_CLICK,0,0)
        else:
            btn.iface_invoke.Invoke()
        time.sleep(.2)

    def rows(self):
        if not self.log.exists(): return []
        result=[]
        for line in self.log.read_text(encoding="utf-8").splitlines():
            try: result.append(json.loads(line))
            except json.JSONDecodeError: pass
        return result

    def latest(self):
        return next((r["data"]["metrics"] for r in reversed(self.rows()) if r["kind"]=="sample"),{})

    def navigate(self, path):
        box=self.form.child_window(control_type="Edit",found_index=0).wrapper_object()
        win.SendMessage(self.owned(box.handle),wc.WM_SETTEXT,0,str(path))
        self.button("이동")
        until(lambda:self.form.child_window(title=path.name,control_type="Text").exists(timeout=.15),str(path))

    def items(self, table):
        return self.node(table,"Table").children(control_type="ListItem")

    def select(self, table, suffixes):
        items=self.items(table)
        for item in items:
            if item.iface_selection_item.CurrentIsSelected: item.iface_selection_item.RemoveFromSelection()
        for index,suffix in enumerate(suffixes):
            item=next(i for i in items if i.window_text().endswith(suffix))
            try: item.iface_scroll_item.ScrollIntoView()
            except Exception: pass
            if index==0:
                hwnd=self.owned(self.node(table,"Table").handle)
                rect=item.rectangle()
                x,y=win.ScreenToClient(hwnd,(rect.left+25,(rect.top+rect.bottom)//2))
                win.PostMessage(hwnd,wc.WM_LBUTTONDOWN,1,(y<<16)|x)
                win.PostMessage(hwnd,wc.WM_LBUTTONUP,0,(y<<16)|x)
                time.sleep(.12)
            else: item.iface_selection_item.AddToSelection()
        time.sleep(.3)

    def open(self,name):
        self.select("파일 탐색기",[name])
        # Native list activation through the dedicated Open button.
        for button in self.form.descendants(title="열기",control_type="Button"):
            if button.handle:
                win.PostMessage(self.owned(button.handle),wc.BM_CLICK,0,0)
                break
        until(lambda:(m:=self.latest()).get("media",{}).get("Path","").endswith(name)
              and m["media"]["Loaded"] and m["Frames"]>0,"open "+name)
        time.sleep(.5)

    def shot(self, output, hwnd=None):
        owned.capture(self.proc.pid,self.owned(hwnd or self.hwnd),output)

    def finish(self):
        win.PostMessage(self.owned(self.hwnd),wc.WM_CLOSE,0,0)
        assert self.proc.wait(timeout=15)==0


def geometry(p, chart_dir, out):
    p.navigate(chart_dir)
    results={}
    for f in sorted(chart_dir.glob("*.mp4")):
        p.open(f.name)
        screen=p.node("한쪽 눈 미리보기","Pane").handle
        shot=out/(f.stem+".png")
        # Child PrintWindow alone may exclude swapchain composition. Capture the composed client, then crop.
        p.shot(shot)
        shot_image=Image.open(shot)
        x,y=win.ScreenToClient(p.hwnd,win.ClientToScreen(screen,(0,0)))
        _,_,w,h=win.GetClientRect(screen)
        eye=shot_image.crop((x,y,x+w,y+h)); eye.save(shot)
        pix=np.asarray(eye,dtype=float)
        line=pix[int(.50*h)]
        red=float(np.mean(line[:,0]>line[:,2]+55)); blue=float(np.mean(line[:,2]>line[:,0]+55))
        green=np.where(line[:,1]>np.maximum(line[:,0],line[:,2])+55)[0]
        stripe=float(np.median(green)/w) if len(green) else -1
        if f.stem.startswith("Flat"): expected=.6
        else:
            angle=math.radians(36 if f.stem.startswith("VR360") else 18)
            expected=.5+math.tan(angle)/(2*(w/h)*math.tan(math.radians(38)))
        assert abs(stripe-expected)<.025,(f.stem,stripe,expected)
        assert (blue if "RL" in f.stem else red)>.85,(f.stem,red,blue)
        results[f.stem]={"green_line_x":round(stripe,4),"expected_x":round(expected,4),
            "red_fraction":round(red,3),"blue_fraction":round(blue,3),"size":[w,h]}
        # Equirectangular and equidistant projections agree along the equator.
        # Compare the separate latitude marker away from the optical axis.
        column=pix[:,int(.84*w)]
        white=np.where(column.min(axis=1)>155)[0]
        measured_y=float(np.median(white)/h)
        tangent=math.tan(math.radians(38))
        ray_x=(2*.84-1)*(w/h)*tangent
        if f.stem.startswith("Fisheye"):
            low,high=0.,2.
            for _ in range(36):
                y=(low+high)/2
                radial=math.hypot(ray_x,y)
                if y*math.atan(radial)/radial < .1*math.pi: low=y
                else: high=y
            expected_y=.5-(low+high)/(4*tangent)
        elif f.stem.startswith("Flat"): expected_y=.5-.1*(w/h)/2
        else: expected_y=.5-math.tan(math.pi*.1)*math.hypot(1,ray_x)/(2*tangent)
        assert abs(measured_y-expected_y)<.009,(f.stem,measured_y,expected_y)
        results[f.stem].update(off_axis_y=round(measured_y,4),expected_off_axis_y=round(expected_y,4))
        if f.stem.startswith("Flat"):
            column=pix[:,w//3]; lit=np.where(column[:,0]>column[:,2]+55)[0]
            ratio=w/(lit[-1]-lit[0]+1);assert abs(ratio-2)<.04,ratio
            results[f.stem]["displayed_source_aspect"]=round(ratio,3)
    return results


def exercise(exe, v2, out):
    work=Path(tempfile.mkdtemp(prefix="Parallax-PC-validation-"))
    root=work/"library"; expected=make_library(v2,root)
    chart_dir=work/"charts"; charts(chart_dir)
    print(work,flush=True)
    report={"exe_sha256":hashlib.sha256(exe.read_bytes()).hexdigest(),
            "player_dll_sha256":hashlib.sha256(exe.with_suffix(".dll").read_bytes()).hexdigest()}
    # A no-argument launch resolves the real default folder via Windows Known Folders.
    # Redirect only this child's profile so the operator's own history is preserved.
    user=work/"no-argument-user"
    local=user/"AppData"/"Local"
    local.mkdir(parents=True)
    plain=subprocess.Popen([str(exe)],env=dict(os.environ,USERPROFILE=str(user),LOCALAPPDATA=str(local),
        XR_RUNTIME_JSON=str(work/"missing-test-runtime.json")))
    hwnd=until(lambda:next((h for h in windows(plain.pid) if win.IsWindowVisible(h)
        and win.GetWindowText(h)=="Parallax Player · PC"),0),"no-argument PC window",30)
    assert all(not win.IsWindowVisible(h) for h in windows(plain.pid) if win.GetClassName(h)=="Parallax Player")
    win.PostMessage(hwnd,wc.WM_CLOSE,0,0)
    assert plain.wait(timeout=15)==0
    assert (local/"ParallaxPlayer"/"Resume"/"pc-window.json").is_file()
    report["no_argument_launch"]="Owned PC window, hidden fallback window, clean close"
    p=Player(exe,work,1)
    try:
        report["display_dpi"]=ctypes.windll.user32.GetDpiForWindow(p.hwnd)
        report["default_client_px"]=win.GetClientRect(p.hwnd)[2:]
        assert all(not win.IsWindowVisible(h) for h in windows(p.proc.pid) if win.GetClassName(h)=="Parallax Player")
        first=root/expected["modified_desc_folder"]; second=root/expected["name_sorted_folder"]
        p.navigate(first)
        table=p.node("파일 탐색기","Table")
        header=next(h for h in table.descendants(control_type="HeaderItem") if h.window_text()=="수정한 날짜")
        hwnd=p.owned(table.descendants(control_type="Header")[0].handle)
        rect=header.rectangle()
        x,y=win.ScreenToClient(hwnd,((rect.left+rect.right)//2,(rect.top+rect.bottom)//2))
        for _ in range(2):
            win.PostMessage(hwnd,wc.WM_LBUTTONDOWN,1,(y<<16)|x)
            win.PostMessage(hwnd,wc.WM_LBUTTONUP,0,(y<<16)|x); time.sleep(.5)
        items=p.items("파일 탐색기")
        assert len(items)==98 and items[1].window_text().endswith("033회.mp4"),[x.window_text() for x in items[:3]]
        p.select("파일 탐색기",["007회.mp4","083회.mp4"]); p.button("대기열에 추가")
        # The order follows the sorted file list, which is distinct from selection click order.
        assert sum(i.iface_selection_item.CurrentIsSelected for i in p.items("파일 탐색기"))==2
        p.shot(out/"library-large.png")
        p.navigate(second)
        assert win.SendMessage(p.owned(p.node("폴더 정렬","ComboBox").handle),wc.CB_GETCURSEL,0,0)==0
        deep=root/expected["deep_folder"]
        p.navigate(deep)
        p.button("상위 폴더")
        until(lambda:p.form.child_window(title=deep.parent.name,control_type="Text").exists(timeout=.15),"parent location")
        p.button("뒤로")
        until(lambda:p.form.child_window(title=deep.name,control_type="Text").exists(timeout=.15),"back location")
        p.navigate(first)
        assert p.items("파일 탐색기")[1].window_text().endswith("033회.mp4")
        assert sum(i.iface_selection_item.CurrentIsSelected for i in p.items("파일 탐색기"))==2
        report["folder_sort"]="033회 first; two selections restored"
        box=p.node("재생목록 이름","ComboBox")
        edit=box.descendants(control_type="Edit")[0]
        win.SendMessage(p.owned(edit.handle),wc.WM_SETTEXT,0,"산책")
        p.button("저장")
        until(lambda:(work/"profile"/"playlists.json").exists(),"saved playlist")
        p.navigate(root)
        p.select("파일 탐색기",[expected["trash_file"],expected["trash_folder"]])
        for yes in (False,True):
            p.button("휴지통으로")
            dialog=until(lambda:next((h for h in windows(p.proc.pid) if win.GetClassName(h)=="#32770" and win.IsWindowVisible(h)),0),"recycle confirmation")
            if not yes: p.shot(out/"recycle-confirmation.png",dialog)
            win.PostMessage(p.owned(win.GetDlgItem(dialog,6 if yes else 7)),wc.BM_CLICK,0,0)
            time.sleep(.35)
            if not yes: assert (root/expected["trash_file"]).exists() and (root/expected["trash_folder"]).is_dir()
        until(lambda:all(not(root/expected[n]).exists() for n in ["trash_file","trash_folder"]),"recycled selection")
        assert all((root/n).is_dir() for n in expected["preserve"])
        report["recycled"]=[expected["trash_file"],expected["trash_folder"]]
        win.MoveWindow(p.hwnd,100,100,1450,920,True);time.sleep(.3)
        report["geometry"]=geometry(p,chart_dir,out)
        p.shot(out/"window-resized.png")
        timeline=p.owned(p.node("재생 위치","Slider").handle)
        _,_,w,h=win.GetClientRect(timeline)
        count=lambda:len([r for r in p.rows() if r["kind"]=="command" and r["data"]["command"]=="seek"])
        for y,x in [(2,.2),(h//2,.8),(h-3,.4)]:
            n=count()
            pos=lambda a:(y<<16)|int(w*a)
            win.PostMessage(timeline,wc.WM_LBUTTONDOWN,1,pos(.5))
            win.PostMessage(timeline,wc.WM_MOUSEMOVE,1,pos(x));time.sleep(.25)
            assert count()==n
            win.PostMessage(timeline,wc.WM_LBUTTONUP,0,pos(x))
            until(lambda:count()==n+1,"seek on release")
        report["seek_releases"]=3
        p.button("음소거")
        until(lambda:p.latest()["media"]["Muted"],"mute")
        volume=p.owned(p.node("음량","Slider").handle)
        win.PostMessage(volume,wc.WM_KEYDOWN,wc.VK_LEFT,0)
        win.PostMessage(volume,wc.WM_KEYUP,wc.VK_LEFT,0)
        until(lambda:p.latest()["media"]["Volume"]<100,"volume key")
        p.button("일시정지")
        until(lambda:p.latest()["media"]["Paused"],"pause")
        paused=p.latest()["media"]["Position"]
        p.button("−10초")
        until(lambda:p.latest()["media"]["Position"]<paused,"skip")
        p.nodes.pop(("일시정지","Button"),None)
        play=next(b for b in p.form.descendants(title="재생",control_type="Button") if b.rectangle().bottom
                  < p.node("현재 대기열","Table").rectangle().top)
        win.PostMessage(p.owned(play.handle),wc.BM_CLICK,0,0)
        until(lambda:not p.latest()["media"]["Paused"],"resume")
        check=p.node("미리보기","CheckBox"); check.iface_toggle.Toggle()
        time.sleep(.5)
        vis=lambda:[r["data"] for r in p.rows() if r["kind"]=="desktop-visibility"]
        before=vis()[-1];assert not before["visible"]
        time.sleep(.9); check.iface_toggle.Toggle()
        until(lambda:vis()[-1]["visible"],"preview restore")
        after=vis()[-1];assert before["presented"]==after["presented"] and abs(after["position"]-before["position"])>.2
        report["hidden_progress"]=[before,after]
        p.button("창 숨기기")
        until(lambda:not win.IsWindowVisible(p.hwnd),"companion hide")
        assert all(not win.IsWindowVisible(h) for h in windows(p.proc.pid) if win.GetClassName(h)=="Parallax Player")
        subprocess.run([str(exe),"--profile",str(work/"profile")],check=True,timeout=5)
        until(lambda:win.IsWindowVisible(p.hwnd),"relaunch restore")
        p.navigate(first)
        report["resized_outer_px"]=win.GetWindowRect(p.hwnd)
    finally: p.finish()
    report["preview"]=next(r["data"] for r in p.rows() if r["kind"]=="desktop-preview")
    p=Player(exe,work,2)
    try:
        until(lambda:p.form.child_window(title=first.name,control_type="Text").exists(timeout=.1),"startup folder")
        left,top,right,bottom=win.GetWindowRect(p.hwnd)
        assert (right-left,bottom-top)==(1450,920),"restored window size"
        assert p.items("파일 탐색기")[1].window_text().endswith("033회.mp4")
        assert sum(i.iface_selection_item.CurrentIsSelected for i in p.items("파일 탐색기"))==2
        edit=p.node("재생목록 이름","ComboBox").descendants(control_type="Edit")[0]
        win.SendMessage(p.owned(edit.handle),wc.WM_SETTEXT,0,"산책")
        p.button("불러오기")
        until(lambda:len(p.items("현재 대기열"))==2,"saved queue restore")
        report["queue_restored"]=2
        p.shot(out/"restored-library.png")
        list_view=p.node("현재 대기열","Table")
        queue_play=next(b for b in list_view.parent().descendants(title="재생",control_type="Button") if b.handle)
        win.PostMessage(p.owned(queue_play.handle),wc.BM_CLICK,0,0)
        until(lambda:p.latest().get("media",{}).get("Path","").endswith("007회.mp4"),"play saved queue")
        p.button("다음")
        until(lambda:p.latest()["media"]["Path"].endswith("083회.mp4"),"next in queue")
        p.button("이전")
        until(lambda:p.latest()["media"]["Path"].endswith("007회.mp4"),"previous in queue")
        win.MoveWindow(p.hwnd,160,100,1920,1080,True)
        until(lambda:p.latest()["media"]["Loaded"],"loaded queue preview")
        time.sleep(.7)
        p.shot(out/"playing-library.png")
        item=p.items("현재 대기열")[0]
        item.iface_selection_item.Select()
        p.button("아래로")
        p.button("목록에서 제거")
        until(lambda:len(p.items("현재 대기열"))==1,"remove queue item")
        assert all((root/path).exists() for path in expected["multi_select_for_queue"])
    finally: p.finish()
    return report


if __name__=="__main__":
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("exe",type=Path); cli.add_argument("v2",type=Path); cli.add_argument("output",type=Path)
    args=cli.parse_args(); args.output.mkdir(parents=True,exist_ok=True)
    ctypes.windll.user32.SetThreadDpiAwarenessContext(-4)
    result=exercise(args.exe.resolve(),args.v2.resolve(),args.output)
    (args.output/"results.json").write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding="utf8")
    print(json.dumps(result,ensure_ascii=False),flush=True)

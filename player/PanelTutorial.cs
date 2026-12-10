using StereoKit;

namespace ParallaxPlayer;

internal sealed partial class Panel
{
    sealed record GuideProgress(bool Finished = false);
    readonly LibraryProfileFile<GuideProgress> guideFile = new(Path.Combine(profile,"vr-tutorial.json"), () => new());
    bool guideChecked, guideActive, guidePlaced;
    int guideIndex;
    Pose guidePose;

    void StartGuide()
    {
        guideIndex = 0;
        guideActive = true;
        guidePlaced = false;
        surface.CancelDrag();
        surface.ResetFocus();
    }

    void CloseGuide()
    {
        try { guideFile.Update(_ => new(true)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn(e.Message); }
        guideActive = false;
        surface.ResetFocus();
    }

    bool ShowGuide(PanelInput input)
    {
        if (!guideChecked)
        {
            guideChecked = true;
            try { if (!guideFile.Read().Finished) StartGuide(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn(e.Message); }
        }
        if (!guideActive) return false;
        bool right = TriggerPressed(input.RightTrigger, ref rightTriggerHeld);
        bool left = TriggerPressed(input.LeftTrigger, ref leftTriggerHeld);
        if (!guidePlaced)
        {
            guidePose = PanelSurface.Anchor(Input.Head);
            guidePlaced = true;
            right = left = false;
        }
        surface.Begin(guidePose,input,right,left,false,guide:true);
        var step = GuideSteps[guideIndex];
        surface.Text(step.Title, 32, 47, 710, PanelType.Title);
        surface.Text($"{guideIndex + 1}/{GuideSteps.Length}", 760, 47, 128, PanelType.Small, right: true);
        surface.GuideExamples(step.Image, step.Caption, step.ControllerImage, step.Hand, step.Control, step.Note);
        surface.Button("guide-skip", "건너뛰기", 32, 488, 145, 54, CloseGuide, type: PanelType.Small);
        bool last = guideIndex == GuideSteps.Length - 1;
        surface.Tool("guide-prev", Symbols.Back, "이전", last ? 646 : 754, 488,
            guideIndex > 0 ? () => guideIndex-- : null, size: 54);
        if (last)
            surface.Button("guide-next", "시작하기", 722, 488, 166, 54, CloseGuide, PanelTone.Primary);
        else
            surface.Tool("guide-next", Symbols.Forward, "다음", 834, 488, () => guideIndex++, primary: true, size: 54);
        surface.End(input.FocusMove,input.Activate);
        surface.SubmitLabels();
        return true;
    }

    sealed record GuideStep(string Title, string Image, string Caption,
        string ControllerImage, string Hand, string Control, string? Note = null);

    static readonly GuideStep[] GuideSteps =
    [
        new("영상 열기", "open", "파일 이름을 누르면 바로 재생돼요.", "trigger", "한 손", "검지 트리거"),
        new("재생목록에 추가", "queue", "파일·폴더를 체크하고 오른쪽 →를 누르세요.", "trigger", "한 손", "검지 트리거", "하위 영상도 추가돼요. 재생은 계속돼요."),
        new("재생 · 일시정지", "play", "한 번 누르면 멈추고 다시 누르면 재생해요.", "a", "오른손", "A 버튼"),
        new("재생바 열고 닫기", "panel", "버튼을 누를 때마다 재생바가 열리거나 닫혀요.", "b", "오른손", "B 버튼"),
        new("장면 찾기", "seek", "스틱을 좌우로 밀거나 타임라인을 끌어 보세요.", "stick", "오른손", "엄지스틱 좌우"),
        new("시차 보정 비교", "compare", "왼쪽 원본과 오른쪽 보정 화면을 비교하세요.", "y", "왼손", "Y 버튼"),
        new("정면 재정렬", "center", "정면으로 삼을 방향을 보고 버튼을 누르세요.", "x", "왼손", "X 버튼"),
        new("창 이동", "move", "아래 손잡이로 옮기세요. 스틱 ↑ 멀리 · ↓ 가까이", "trigger", "한 손", "검지 트리거 유지"),
        new("창 회전", "rotate", "손잡이를 잡은 채 그립을 누르고 손목을 돌리세요.", "grip", "같은 손", "트리거 + 그립 버튼"),
        new("창 곡률 조절", "curve", "손잡이를 잡고 스틱을 밀어요.  ← 펴기 · 휘기 →", "curve", "같은 손", "트리거 + 엄지스틱"),
        new("창 크기 조절", "size", "창 모서리를 잡고 원하는 크기까지 끌어 보세요.", "trigger", "한 손", "검지 트리거 유지"),
        new("창 하나 초기화", "reset", "손잡이 옆 ↻를 누르면 이 창만 초기화돼요.", "trigger", "한 손", "검지 트리거")
    ];
}

internal sealed partial class PanelSurface
{
    readonly Dictionary<string,Material> guideImages = new();

    Material GuideMaterial(string name)
    {
        if (!guideImages.TryGetValue(name,out var mat))
        {
#if ANDROID
            using var asset = MainActivity.Current.Assets!.Open("Tutorial/"+name+".jpg");
            using var buffer = new MemoryStream();
            asset.CopyTo(buffer);
            byte[] bytes = buffer.ToArray();
#else
            byte[] bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Assets","Tutorial",name+".jpg"));
#endif
            var tex = new Tex(TexType.Image,TexFormat.Rgba32);
            tex.SetMemory(bytes,sRGBData:true,blocking:true);
            mat = Material.Unlit.Copy();
            mat.SetTexture("diffuse",tex);
            guideImages[name] = mat;
        }
        return mat;
    }

    internal void GuideExamples(string image, string caption, string controllerImage, string hand, string control, string? note)
    {
        const int top = 102, height = 306, left = 32, leftWidth = 544, right = 608, rightWidth = 280;
        void DrawFrame(string name, int x, int width)
        {
            Block(new Box(x - 2, top - 2, width + 4, height + 4), Edge);
            Mesh.Quad.Draw(GuideMaterial(name),
                Matrix.TRS(Local(x + width / 2, top + height / 2, .005f), FaceViewer,
                    new Vec3(width * Millimeter, height * Millimeter, 1)) * world);
        }
        DrawFrame(image, left, leftWidth);
        DrawFrame("touch-" + controllerImage, right, rightWidth);
        Text(caption, left, note is null ? 438 : 426, leftWidth, PanelType.Small, center: true);
        if (note is not null) Text(note, left, 458, leftWidth, PanelType.Small, center: true);
        Text(control, right, 434, rightWidth, PanelType.Body, center: true);
        Text("기본 배치 · " + hand, right, 465, rightWidth, PanelType.Small, center: true);
    }
}

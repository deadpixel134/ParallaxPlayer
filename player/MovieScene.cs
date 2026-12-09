using StereoKit;

namespace ParallaxPlayer;

internal sealed class MovieScene
{
    // Keep the flat screen behind the 2.35 m library at its original angular size.
    const float FlatDistance=3.2f;
    const float FlatScale=FlatDistance/2.2f;
    readonly Material video;
    readonly Material[] eyes;
    readonly RenderList diagnostic=new();
    Tex? captureTarget;
    readonly CaptionOverlay captions=new();
    internal MovieScene(WindowPlacements placements)
    {
        flatResize = new(placements, "flat", relative: true, moveKey: "move-flat");
        var shader=Shader.FromFile("video.hlsl.sks") ?? throw new InvalidOperationException("Missing video shader");
        video=new(shader) { FaceCull=Cull.None };
        eyes=[video.Copy(),video.Copy()];
        // The movie is a backdrop even when the viewer reopens the menu from another position.
        video.QueueOffset=-100;
        video.DepthWrite=false;
    }
    static Matrix Transform(PlayerState s,Tex movie)
    {
        if(s.Projection!=Projection.Flat) return Matrix.TRS(s.Anchor.position,s.Anchor.orientation,new Vec3(30));
        float ratio=s.Media.PackedAspect>0?(float)s.Media.PackedAspect:(float)movie.Width/movie.Height;
        if(s.Layout==Packing.SBS) ratio/=2;
        if(s.Layout==Packing.TB) ratio*=2;
        float width=FlatScale*Math.Min(2.8f,1.8f*ratio);
        return Matrix.TRS(s.Anchor.position+s.Anchor.Forward*FlatDistance,s.Anchor.orientation,new Vec3(width,width/ratio,1));
    }
    readonly CurvedPatch flatPatch = new();
    readonly WindowResize flatResize;
    WindowCurve MovieCurve(Matrix display) => new(0, .72f * flatResize.Curvature * display.Scale.x);
    (int, Packing) flatSource;

    internal int FlatMoveSource => flatResize.MoveSource;
    internal bool FlatCaptured => flatResize.Active;

    internal bool ResizeFlat(PlayerState state, Tex movie, PanelInput input, bool rightClick, bool leftClick)
    {
        if (state.Projection != Projection.Flat || !state.Media.Loaded) { flatResize.Cancel(); return false; }
        if (flatSource != (state.Media.Generation, state.Layout))
        {
            flatSource = (state.Media.Generation, state.Layout);
            flatResize.Cancel();
        }
        Matrix original = Transform(state, movie);
        // Use the movie's unscaled plane so the handle tolerance is measured in metres.
        var size = original.Scale;
        Matrix plane = Matrix.TR(original.Translation, state.Anchor.orientation);
        var basis = new WindowRect(-500 * size.x, -500 * size.y, 1000 * size.x, 1000 * size.y);
        bool consumed = flatResize.Step(basis, plane, input, rightClick, leftClick, basis.W / 4, basis.H / 4, radius: 0, aspect: true);
        flatResize.DrawMove(basis, plane);
        return consumed;
    }

    internal PanelInput MaskFlat(PlayerState state, Tex movie, PanelInput input)
    {
        if (state.Projection != Projection.Flat || !state.Media.Loaded) return input;
        var display = DisplayTransform(state, movie);
        var inverse = display.Inverse;
        bool Hits(Ray? pointer)
        {
            if (pointer is not {} ray) return false;
            var local = inverse.Transform(ray);
            if (MovieCurve(display).Distance(local) is not {} t) return false;
            var p = local.position + local.direction*t;
            return Math.Abs(p.x) <= .5f && Math.Abs(p.y) <= .5f;
        }
        return input with { RightRay = Hits(input.RightRay) ? null : input.RightRay,
            LeftRay = Hits(input.LeftRay) ? null : input.LeftRay };
    }

    internal Matrix DisplayTransform(PlayerState state, Tex movie)
    {
        var original = Transform(state, movie);
        if (state.Projection != Projection.Flat || flatSource != (state.Media.Generation, state.Layout)) return original;
        var size = original.Scale;
        var basis = new WindowRect(-500 * size.x, -500 * size.y, 1000 * size.x, 1000 * size.y);
        var rect = flatResize.Bounds(basis);
        return Matrix.S(rect.W * .001f, rect.H * .001f, 1) *
            Matrix.T((rect.X + rect.W / 2) * .001f, -(rect.Y + rect.H / 2) * .001f, 0) *
            flatResize.PlacedPlane(basis, Matrix.TR(original.Translation, state.Anchor.orientation));
    }
    void Bind(Material mat,PlayerState s,Tex movie,int eye,EyeOffset offsets)
    {
        mat.SetTexture("movie",movie);
        float aspect=s.Media.PackedAspect>0?(float)s.Media.PackedAspect:(float)movie.Width/movie.Height;
        if(s.Layout==Packing.SBS)aspect/=2;
        if(s.Layout==Packing.TB)aspect*=2;
        mat.SetVector("lens",new Vec4(s.FisheyeFov*MathF.PI/360,.5f*Math.Min(1,1/aspect),.5f*Math.Min(1,aspect),0));
        mat.SetVector("mode",new Vec4((int)s.Projection,(int)s.Layout,s.Swap?1:0,eye));
        mat.SetVector("sampleInfo",new Vec4(1f/movie.Width,1f/movie.Height,offsets.Left,offsets.Right));
    }
    public void Draw(PlayerState s,Tex movie,EyeOffset offsets,bool shadeVideo)
    {
        Bind(video,s,movie,-1,offsets);
        video.SetFloat("menuShade",shadeVideo ? .88f : 0);
        var display = DisplayTransform(s,movie);
        var mesh = s.Projection != Projection.Flat ? Mesh.Cube : flatResize.Curvature == 0 ? Mesh.Quad :
            flatPatch.Get(1,1,0,MovieCurve(display),flip:true);
        mesh.Draw(video,display);
        if(s.Media.Subtitle!="no" && !(shadeVideo && s.Projection==Projection.Flat))captions.Draw(s.Media.Caption,Input.Head,s.CaptionDistance);
    }
    // Identical material/pixel shader to the HMD pass. A forced eye is needed
    // when the auxiliary render target has only one view.
    public void RenderEye(Tex target,int eye,PlayerState s,Tex movie,Pose camera,float fov,bool caption,EyeOffset offset=default)
    {
        var mat=eyes[eye];
        Bind(mat,s,movie,eye,offset);
        diagnostic.Clear();
        diagnostic.Add(s.Projection==Projection.Flat?Mesh.Quad:Mesh.Cube,mat,Transform(s,movie),Color.White);
        if (caption && s.Media.Subtitle!="no") captions.Draw(s.Media.Caption,camera,s.CaptionDistance,diagnostic);
        // In 0.3.11 render_list_draw_now passes this matrix straight to
        // render_draw_queue as the view. Supply world-to-camera explicitly.
        diagnostic.DrawNow(target,camera.ToMatrix().Inverse,Matrix.Perspective(fov,(float)target.Width/target.Height,.01f,100),Color.Black);
    }
    internal void RenderDesktopEye(Tex target, PlayerState state, Tex movie, EyeOffset offset)
    {
        float fov = 76;
        if (state.Projection == Projection.Flat)
        {
            var size = Transform(state, movie).Scale;
            float fitHeight = Math.Max(size.y, size.x * target.Height / target.Width);
            fov = 2 * MathF.Atan(fitHeight / (2 * FlatDistance)) * 180 / MathF.PI;
        }
        RenderEye(target, 0, state, movie, state.Anchor, fov, true, offset);
    }
    public void Dump(string prefix,PlayerState s,Tex movie,float yaw,float pitch,bool unwrap,EyeOffset offset)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(prefix))!);
        if(unwrap) s=s with { Projection=Projection.Flat };
        int w=512,h=512;
        var camera=s.Anchor;
        camera.orientation=Quat.FromAngles(pitch,yaw,0)*camera.orientation;
        var target=captureTarget??=Tex.RenderTarget(w,h,1,TexFormat.Rgba32,TexFormat.Depth16);
        float fov=unwrap?2f*MathF.Atan(.9f*FlatScale/FlatDistance)*180/MathF.PI:90f;
        for(int eye=0;eye<2;eye++)
        {
            RenderEye(target,eye,s,movie,camera,fov,true,offset);
            var pix=target.GetColorData<Color32>();
            using var stream=new FileStream(prefix+(eye==0?"-L.ppm":"-R.ppm"),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            stream.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{w} {h}\n255\n"));
            byte[] row=new byte[w*3];
            for(int y=0;y<h;y++)
            {
                for(int x=0;x<w;x++)
                {
                    var p=pix[y*w+x]; row[x*3]=p.r; row[x*3+1]=p.g; row[x*3+2]=p.b;
                }
                stream.Write(row);
            }
        }
    }
}

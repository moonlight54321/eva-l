using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EvaPlay {
internal sealed partial class Companion {
    // Both portraits share the expression cels. Keep registration offsets in 1254px source coordinates.
    readonly Canvas portrait=new Canvas { Width=192,Height=208,IsHitTestVisible=false };
    readonly Image baseLayer=new Image(),gaze=new Image(),lips=new Image();
    BitmapSource restCel,closerCel,listenCel,smileCel;
    Border touch;
    enum Look { Closer, Portrait, Full }
    Look look=Look.Closer;
    bool full { get { return look==Look.Full; } }
    bool wasTalking,wasListening;
    int eyeDrawing=-1,lipDrawing=-1;
    long lookUntil,smileUntil,lastLips;
    double envelope;
    const double PSize=184,SourceScale=PSize/1254.0;
    const double CloserEyeX=0,CloserEyeY=0,CloserLipX=0,CloserLipY=0;
    static BitmapSource Cel(string name,string folder="portrait"){
        var b=new BitmapImage();
        b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.UriSource=new Uri(Asset(Path.Combine(folder,name+".png")));b.EndInit();b.Freeze();
        return b;
    }
    void AddLayer(Image layer,Geometry region){
        layer.Width=PSize;layer.Height=PSize;
        RenderOptions.SetBitmapScalingMode(layer,BitmapScalingMode.HighQuality);
        if(region!=null){
            region=region.Clone();
            region.Transform=new ScaleTransform(SourceScale,SourceScale);
            region.Freeze();layer.Clip=region;
        }
        Put(portrait,layer,4,22);
    }
    // Fade the edges of the registered expression layers into the warmer blush.
    static void SoftPatch(DrawingContext dc,double x,double y,double rx,double ry,double core){
        var s=new RadialGradientBrush();
        s.GradientStops.Add(new GradientStop(Colors.Black,0));
        s.GradientStops.Add(new GradientStop(Colors.Black,core));
        s.GradientStops.Add(new GradientStop(Colors.Transparent,1));
        var p=new Point(x,y);
        dc.PushTransform(new RotateTransform(-15,x,y));
        dc.DrawEllipse(s,null,p,rx,ry);
        dc.Pop();
    }
    static Brush FaceMask(bool eyes){
        var group=new DrawingGroup();
        using(var dc=group.Open()){
            if(eyes){
                SoftPatch(dc,508,574,131,73,.62);
                SoftPatch(dc,731,513,126,75,.62);
            }else SoftPatch(dc,665,685,72,54,.70);
        }
        var mask=new DrawingBrush(group){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,1254,1254),Stretch=Stretch.Fill};
        mask.Freeze();
        return mask;
    }
    readonly Brush eyesMask=FaceMask(true),lipsMask=FaceMask(false);
    void BuildArt(){
        restCel=Cel("idle");listenCel=Cel("listen");smileCel=Cel("smile");
        if(File.Exists(Asset(@"closer\idle.png"))){
            try{closerCel=Cel("idle","closer");}catch(Exception ex){Log(ex);}
        }
        AddLayer(baseLayer,null);
        // Include the brows and eyelashes, keeping hair, earrings, jaw and shoulders registered.
        AddLayer(gaze,Geometry.Parse("M 392,505 Q 570,424 753,393 L 841,437 L 815,560 Q 754,565 625,618 Q 506,662 444,655 Z"));
        AddLayer(lips,new EllipseGeometry(new Point(667,686),63,43));
        Put(body,portrait,0,0);
    }
    void LayoutArt(){
        if(look==Look.Closer && closerCel==null)look=Look.Portrait;
        bool closer=look==Look.Closer;
        baseLayer.Source=closer?closerCel:restCel;
        gaze.OpacityMask=closer?eyesMask:null;
        lips.OpacityMask=closer?lipsMask:null;
        Canvas.SetLeft(gaze,4+(closer?CloserEyeX*SourceScale:0));
        Canvas.SetTop(gaze,22+(closer?CloserEyeY*SourceScale:0));
        Canvas.SetLeft(lips,4+(closer?CloserLipX*SourceScale:0));
        Canvas.SetTop(lips,22+(closer?CloserLipY*SourceScale:0));
        portrait.Visibility=full?Visibility.Collapsed:Visibility.Visible;
        sprite.Visibility=full?Visibility.Visible:Visibility.Collapsed;
        touch.Width=full?106:158;touch.Height=full?165:146;
        Canvas.SetLeft(touch,(192-touch.Width)/2);
        Canvas.SetTop(touch,full?35:57);
        mouth.Visibility=Visibility.Collapsed;
        Canvas.SetTop(bar,full?257:254);
        oldKey=-1;
        if(full)Frame(0,0);else DrawFace(0,0);
        Centre(bar);
    }
    void ChooseLook(Look selection){
        look=selection;LayoutArt();Save();
        if(!full)lookUntil=Now+970;
        else Act(3,1050);
    }
    void DrawFace(int eyes,int lip){
        if(eyeDrawing!=eyes){
            eyeDrawing=eyes;
            gaze.Source=eyes==2?smileCel:eyes==1?listenCel:null;
        }
        if(lipDrawing!=lip){
            lipDrawing=lip;
            lips.Source=lip==2?smileCel:lip==1?listenCel:null;
        }
    }
    void Expression(long t,bool talking){
        bool listening=mic.Active && !mutedForPlayback;
        if(!wasListening && listening)lookUntil=t+970;
        if(!wasTalking && talking)lookUntil=t+650;
        if(wasTalking && !talking){smileUntil=t+315;envelope=0;}
        wasListening=listening;wasTalking=talking;
        int eye=0,lip=0;
        bool blink=Blink(t);
        if(action==3 && t<actionEnd)eye=1;
        if(t<lookUntil || listening || (t<actionEnd && action==8))eye=1;
        if(listening && !talking && t+520<lookUntil)lip=1;
        if((dragging||press||t<smileUntil||(t<actionEnd && action==4))&&!talking){eye=2;lip=0;}
        if(talking){
            double amp=playing?Level():voice.Level;
            envelope=amp>envelope ? .84*amp+.16*envelope:.56*amp+.44*envelope;
            if(t-lastLips<67)lip=Math.Max(0,lipDrawing);
            else{
                lip=envelope<.09?0:envelope<.52?1:2;
                if(lip!=lipDrawing)lastLips=t;
            }
        }
        if(blink)eye=2;
        DrawFace(eye,lip);
    }
}
}

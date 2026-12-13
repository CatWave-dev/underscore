using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Morpher;

namespace Cutter
{
    public enum ClipKind { Video, Picture, Sound }

    // One piece of the film: a part of a video, a picture shown for a while, or (in a sound-only project) a part of a sound.
    public sealed class Clip
    {
        public string Path = "";
        public ClipKind Kind;
        public MediaInfo Info;
        public double In, Out;                  // the part of the source that is kept, in seconds (a picture: Out - In = how long it shows)
        public int Turns;                       // quarter turns to the right, 0..3 (after the mirror)
        public bool Mirror;
        public double CropX, CropY, CropW = 1, CropH = 1;       // the part of the turned picture that is kept, as fractions
        public double Speed = 1;
        public int Volume = 100;                // percent
        public bool Mute;
        public double FadeIn, FadeOut;          // seconds, picture and sound
        public string Look = "";                // "", "bw", "sepia", "vivid", "warm", "cold"
        public int Light, Contrast, Colour;     // -100..100
        public double Gap;                      // seconds of nothing (black, silence) before it on the timeline
        public string Fx = "";                  // effects on its picture, joined by commas: blur, sharp, edges, grain, pixels, zoom
        public string Sfx = "";                 // effects on its sound: even, clean, echo, deep, high

        public bool Has(string fx) { return ("," + Fx + ",").Contains("," + fx + ","); }
        public bool HasS(string fx) { return ("," + Sfx + ",").Contains("," + fx + ","); }

        // a list of effects with one of them switched on or off
        public static string Toggle(string list, string id)
        {
            var l = (list ?? "").Split(',').Where(x => x.Length > 0).ToList();
            if (!l.Remove(id)) l.Add(id);
            return string.Join(",", l);
        }

        public double Length { get { return Math.Max(0, Out - In) / (Speed > 0 ? Speed : 1); } }       // on the timeline
        public bool HasCrop { get { return CropX > 0.0005 || CropY > 0.0005 || CropW < 0.9995 || CropH < 0.9995; } }
        public bool HasSound { get { return Kind != ClipKind.Picture && Info != null && Info.AudioStreams > 0 && !Mute; } }
        public string Name { get { try { return System.IO.Path.GetFileName(Path); } catch { return Path; } } }
        // nothing but its start and end were touched
        public bool OnlyCut { get { return Turns == 0 && !Mirror && !HasCrop && Speed == 1 && Volume == 100 && !Mute && FadeIn == 0 && FadeOut == 0 && Look == "" && Light == 0 && Contrast == 0 && Colour == 0 && Fx == "" && Sfx == ""; } }

        public Clip Clone() { return (Clip)MemberwiseClone(); }

        // the size of its picture as it is shown: turned and cropped
        public void ShownSize(out double w, out double h)
        {
            double sw = Info == null ? 0 : Info.Width, sh = Info == null ? 0 : Info.Height;
            if (Turns % 2 != 0) { double t = sw; sw = sh; sh = t; }
            w = sw * CropW;
            h = sh * CropH;
        }

        // turning the picture turns its crop rectangle with it
        public void TurnRight()
        {
            double x = 1 - (CropY + CropH), y = CropX, w = CropH, h = CropW;
            CropX = x; CropY = y; CropW = w; CropH = h;
            Turns = (Turns + 1) % 4;
        }

        public void TurnLeft() { TurnRight(); TurnRight(); TurnRight(); }

        // mirrored left-right, as seen now (whatever the turns)
        public void Flip()
        {
            CropX = 1 - (CropX + CropW);
            Mirror = !Mirror;
            Turns = (4 - Turns) % 4;
        }
    }

    // A sound laid UNDER the film (music, a voice): it does not make the film longer.
    public sealed class Sound
    {
        public string Path = "";
        public MediaInfo Info;
        public double In, Out;                  // the part of the sound that is used
        public double At;                       // where it starts on the timeline
        public int Volume = 100;
        public double FadeIn, FadeOut;

        public double Length { get { return Math.Max(0, Out - In); } }
        public string Name { get { try { return System.IO.Path.GetFileName(Path); } catch { return Path; } } }
        public Sound Clone() { return (Sound)MemberwiseClone(); }
    }

    // Something laid OVER the film for a while: a picture, or some words. It sits still, or travels from one place to another.
    public sealed class Over
    {
        public bool IsText;
        public string Path = "";                // a picture
        public MediaInfo Info;
        public string Text = "";                // words
        public string Colour = "white";         // words: white, black, yellow, red, cyan
        public bool Box;                        // words: a dark box behind them
        public double At, Len = 4;              // when it shows, on the timeline
        public double X = 0.5, Y = 0.5;         // its middle, as fractions of the film's picture
        public double Size = 0.35;              // a picture: its width as a part of the film's width. words: their height as a part of the film's height
        public bool Moves;                      // it travels to (X2, Y2) while it shows
        public double X2 = 0.5, Y2 = 0.5;
        public bool Soft;                       // it appears and goes softly

        public string Name { get { try { return IsText ? Text.Replace('\n', ' ') : System.IO.Path.GetFileName(Path); } catch { return Path; } } }
        public Over Clone() { return (Over)MemberwiseClone(); }
        public bool Shows { get { return Len > 0.02 && (IsText ? Text.Trim().Length > 0 : Path.Length > 0); } }

        // where its middle is at a moment of the film
        public void Place(double time, out double x, out double y)
        {
            double p = Moves && Len > 0 ? Math.Max(0, Math.Min(1, (time - At) / Len)) : 0;
            x = X + (X2 - X) * p;
            y = Y + (Y2 - Y) * p;
        }

        // how much of it is seen at a moment (1 = all of it)
        public double Seen(double time)
        {
            if (time < At || time >= At + Len) return 0;
            if (!Soft) return 1;
            double d = Math.Min(0.4, Len / 3);
            return d <= 0 ? 1 : Math.Max(0, Math.Min(1, Math.Min((time - At) / d, (At + Len - time) / d)));
        }
    }

    public sealed class Project
    {
        public List<Clip> Clips = new List<Clip>();
        public List<Sound> Sounds = new List<Sound>();
        public List<Over> Overs = new List<Over>();
        public string Frame = "";               // "" = the shape of the first clip; else "16:9", "9:16", "1:1", "4:3", "4:5"
        public bool Fill = true;                // a clip of another shape fills the frame (its edges are cut); false = it fits, with black bars
        public bool Fast;                       // one clip, only cut: no re-encode (instant, no loss; it starts on the key picture before the cut)

        public double Length { get { return Clips.Sum(c => c.Gap + c.Length); } }
        public bool SoundOnly { get { return Clips.Count > 0 && Clips.All(c => c.Kind == ClipKind.Sound); } }
        public bool CanBeFast { get { return Clips.Count == 1 && Clips[0].Kind != ClipKind.Picture && Clips[0].OnlyCut && Clips[0].Gap < 0.02 && Sounds.Count == 0 && Overs.Count == 0 && Frame == "" && !GifOnly; } }

        // a film made of gifs (and still pictures) only, with no sound under it: it is saved as a gif again
        public bool GifOnly
        {
            get
            {
                return Sounds.Count == 0 && Clips.Count > 0 && Clips.All(c => c.Kind == ClipKind.Picture || (c.Kind == ClipKind.Video && Formats.ExtOf(c.Path) == "gif"))
                    && Clips.Any(c => c.Kind == ClipKind.Video);
            }
        }

        public Project Clone()
        {
            return new Project { Clips = Clips.Select(c => c.Clone()).ToList(), Sounds = Sounds.Select(s => s.Clone()).ToList(), Overs = Overs.Select(o => o.Clone()).ToList(), Frame = Frame, Fill = Fill, Fast = Fast };
        }

        // where a clip starts on the timeline
        public double StartOf(int index)
        {
            double t = 0;
            for (int i = 0; i < index && i < Clips.Count; i++) t += Clips[i].Gap + Clips[i].Length;
            return index < Clips.Count ? t + Clips[index].Gap : t;
        }

        // the clip under a moment of the timeline, and how far into that clip (timeline seconds);
        // -1 where there is nothing (the black before a clip that was moved away)
        public int ClipAt(double time, out double into)
        {
            double t = 0;
            into = 0;
            for (int i = 0; i < Clips.Count; i++)
            {
                double start = t + Clips[i].Gap, len = Clips[i].Length;
                if (time < start - 1e-9) return -1;
                if (time < start + len || i == Clips.Count - 1) { into = Math.Max(0, Math.Min(len, time - start)); return i; }
                t = start + len;
            }
            return -1;
        }

        // Cuts the clip under that moment in two. False when the moment is too close to one of its ends.
        public bool Split(double time)
        {
            double into;
            int i = ClipAt(time, out into);
            if (i < 0) return false;
            Clip c = Clips[i];
            if (into < 0.05 || into > c.Length - 0.05) return false;
            double at = c.In + into * c.Speed;                 // in the source
            Clip second = c.Clone();
            second.In = at;
            second.Gap = 0;
            second.FadeIn = 0;
            c.Out = at;
            c.FadeOut = 0;
            Clips.Insert(i + 1, second);
            return true;
        }

        // The size of the film. The first clip with a picture decides; a chosen frame shape is cut out of (or put
        // around) that size. Always even numbers: video encoders ask for it.
        public void Size(out int w, out int h)
        {
            w = h = 0;
            Clip first = Clips.FirstOrDefault(c => c.Kind != ClipKind.Sound && c.Info != null && c.Info.Width > 0);
            if (first == null) return;
            double fw, fh;
            first.ShownSize(out fw, out fh);
            double a = Aspect(Frame);
            if (a > 0)
            {
                bool wider = fw / fh > a;
                if (Fill == wider) fw = fh * a; else fh = fw / a;       // fill: the biggest such shape inside; fit: the smallest around
            }
            // a film that starts with a photo is not made as big as the photo (1920 on its long side); nothing goes past 4K
            double most = first.Kind == ClipKind.Picture ? 1920 : 3840, big = Math.Max(fw, fh);
            if (big > most) { fw *= most / big; fh *= most / big; }
            w = Math.Max(2, (int)Math.Round(fw / 2) * 2);
            h = Math.Max(2, (int)Math.Round(fh / 2) * 2);
        }

        public static double Aspect(string frame)
        {
            switch (frame)
            {
                case "16:9": return 16.0 / 9;
                case "9:16": return 9.0 / 16;
                case "1:1": return 1;
                case "4:3": return 4.0 / 3;
                case "4:5": return 4.0 / 5;
            }
            return 0;
        }

        public double Fps
        {
            get
            {
                Clip v = Clips.FirstOrDefault(c => c.Kind == ClipKind.Video && c.Info != null && c.Info.Fps > 0);
                double f = v == null ? 30 : v.Info.Fps;
                return Math.Max(10, Math.Min(60, f));
            }
        }

        // a new clip for a file, whole; null when the file cannot be used
        public static Clip Make(MediaInfo m, double pictureSeconds = 4)
        {
            if (m == null || m.Error.Length > 0) return null;
            if (m.Kind == Kind.Video || m.Kind == Kind.Animation) return m.Duration > 0 ? new Clip { Path = m.Path, Info = m, Kind = ClipKind.Video, In = 0, Out = m.Duration } : null;
            if (m.Kind == Kind.Picture)
            {
                // A photo taken with the camera on its side: the engine sets it upright by itself (it obeys the note the
                // camera left in the file), but the size read from the file is the stored one. The size is put right here.
                var c = new Clip { Path = m.Path, Info = m, Kind = ClipKind.Picture, In = 0, Out = pictureSeconds };
                int turns;
                bool mirror;
                Imaging.Orientation(m.Path, out turns, out mirror);
                if (turns % 2 != 0) { int w = m.Width; m.Width = m.Height; m.Height = w; }
                return c;
            }
            if (m.Kind == Kind.Audio) return m.Duration > 0 ? new Clip { Path = m.Path, Info = m, Kind = ClipKind.Sound, In = 0, Out = m.Duration } : null;
            return null;
        }
    }

    // Turns a project into the ffmpeg command that makes the film.
    public static class Render
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string N(double v) { return v.ToString("0.######", Inv); }

        const string SoundShape = "aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo";

        // the extension of the result
        public static string OutExt(Project p)
        {
            if (p.Clips.Count == 0) return "mp4";
            string e = Formats.ExtOf(p.Clips[0].Path);
            if (p.Fast && p.CanBeFast) return e.Length > 0 ? e : "mp4";
            if (!p.SoundOnly) return p.GifOnly ? "gif" : "mp4";
            return e == "m4a" || e == "ogg" || e == "opus" || e == "wav" || e == "flac" ? e : "mp3";
        }

        static string Looks(Clip c)
        {
            var f = new List<string>();
            switch (c.Look)
            {
                case "bw": f.Add("hue=s=0"); break;
                case "sepia": f.Add("colorchannelmixer=.393:.769:.189:0:.349:.686:.168:0:.272:.534:.131"); break;
                case "vivid": f.Add("eq=saturation=1.35:contrast=1.08"); break;
                case "warm": f.Add("colortemperature=temperature=4600"); break;
                case "cold": f.Add("colortemperature=temperature=9500"); break;
                case "vintage": f.Add("curves=preset=vintage"); break;
                case "faded": f.Add("eq=contrast=0.8:brightness=0.07:saturation=0.75"); break;
                case "cinema": f.Add("colorbalance=rs=-0.09:bs=0.09:rh=0.09:bh=-0.09"); break;
                case "negative": f.Add("negate"); break;
            }
            if (c.Light != 0 || c.Contrast != 0 || c.Colour != 0)
                f.Add("eq=brightness=" + N(c.Light / 100.0 * 0.35) + ":contrast=" + N(1 + c.Contrast / 100.0 * 0.6) + ":saturation=" + N(Math.Max(0, 1 + c.Colour / 100.0)));
            return string.Join(",", f);
        }

        // The picture of one clip, brought to the size, shape and pace of the film.
        // 'at' = for ONE still picture of the clip, how far into it (seconds); -1 = the moving clip
        static string PictureChain(Clip c, int w, int h, double fps, bool fill, double at = -1)
        {
            var f = new List<string> { "setpts=PTS-STARTPTS" };
            if (c.Mirror) f.Add("hflip");
            for (int i = 0; i < c.Turns; i++) f.Add("transpose=1");
            if (c.HasCrop) f.Add("crop=iw*" + N(c.CropW) + ":ih*" + N(c.CropH) + ":iw*" + N(c.CropX) + ":ih*" + N(c.CropY));
            string looks = Looks(c);
            if (looks.Length > 0) f.Add(looks);
            if (fill) f.Add("scale=" + w + ":" + h + ":force_original_aspect_ratio=increase:flags=lanczos,crop=" + w + ":" + h);
            else f.Add("scale=" + w + ":" + h + ":force_original_aspect_ratio=decrease:flags=lanczos,pad=" + w + ":" + h + ":(ow-iw)/2:(oh-ih)/2:black");
            // effects, on the picture at the size of the film (so they look the same whatever the source)
            if (c.Has("pixels"))
            {
                int k = Math.Max(8, h / 36);
                f.Add("scale=" + Math.Max(2, w / k) + ":" + Math.Max(2, h / k) + ":flags=neighbor,scale=" + w + ":" + h + ":flags=neighbor");
            }
            if (c.Has("blur")) f.Add("gblur=sigma=" + N(Math.Max(1.5, h / 70.0)));
            if (c.Has("sharp")) f.Add("unsharp=5:5:1.3:5:5:0");
            if (c.Has("grain")) f.Add("noise=alls=16:allf=t+u");
            if (c.Has("edges")) f.Add("vignette=PI/4.2");
            f.Add("setsar=1");
            if (c.Kind == ClipKind.Video && c.Speed != 1) f.Add("setpts=PTS/" + N(c.Speed));
            f.Add("fps=" + N(fps));
            if (c.Has("zoom"))
            {
                // the picture comes slowly closer: 14 % over the whole clip
                double len0 = Math.Max(0.1, c.Length);
                if (at >= 0)
                {
                    string k = N(1 + 0.14 * Math.Max(0, Math.Min(1, at / len0)));
                    f.Add("crop=trunc(iw/" + k + "/2)*2:trunc(ih/" + k + "/2)*2,scale=" + w + ":" + h + ":flags=bicubic");
                }
                else
                {
                    long frames = Math.Max(1, (long)Math.Round(len0 * fps));
                    f.Add("scale=" + (w * 2) + ":" + (h * 2) + ":flags=bicubic,zoompan=z='1+0.14*on/" + frames + "':x='iw/2-(iw/zoom/2)':y='ih/2-(ih/zoom/2)':d=1:s=" + w + "x" + h + ":fps=" + N(fps));
                }
                f.Add("setsar=1");
            }
            f.Add("format=yuv420p");
            double len = c.Length;
            if (c.FadeIn > 0) f.Add("fade=t=in:st=0:d=" + N(Math.Min(c.FadeIn, len)));
            if (c.FadeOut > 0) f.Add("fade=t=out:st=" + N(Math.Max(0, len - c.FadeOut)) + ":d=" + N(Math.Min(c.FadeOut, len)));
            return string.Join(",", f);
        }

        static string SoundChain(Clip c)
        {
            var f = new List<string> { "asetpts=PTS-STARTPTS" };
            if (c.Speed != 1) f.Add("atempo=" + N(Math.Max(0.5, Math.Min(2, c.Speed))));
            if (c.Sfx.Length > 0)
            {
                f.Add("aresample=48000");
                if (c.HasS("clean")) f.Add("afftdn=nf=-25");
                if (c.HasS("deep")) f.Add("asetrate=39360,aresample=48000,atempo=1.2195");
                if (c.HasS("high")) f.Add("asetrate=58560,aresample=48000,atempo=0.8197");
                if (c.HasS("echo")) f.Add("aecho=0.8:0.7:130:0.3");
                if (c.HasS("even")) f.Add("dynaudnorm=f=250:g=15");
            }
            if (c.Volume != 100) f.Add("volume=" + N(c.Volume / 100.0));
            double len = c.Length;
            if (c.FadeIn > 0) f.Add("afade=t=in:st=0:d=" + N(Math.Min(c.FadeIn, len)));
            if (c.FadeOut > 0) f.Add("afade=t=out:st=" + N(Math.Max(0, len - c.FadeOut)) + ":d=" + N(Math.Min(c.FadeOut, len)));
            f.Add(SoundShape);
            return string.Join(",", f);
        }

        // where the small text files for words go (the window gives its own temporary folder)
        public static string TextDir = "";

        static string font;
        static string Font
        {
            get
            {
                if (font != null) return font;
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                foreach (string name in new[] { "segoeuib.ttf", "arialbd.ttf", "arial.ttf", "tahoma.ttf" })
                    if (System.IO.File.Exists(System.IO.Path.Combine(dir, name))) return font = System.IO.Path.Combine(dir, name);
                return font = System.IO.Path.Combine(dir, "arial.ttf");
            }
        }

        // Words in a script Segoe UI cannot draw (Chinese, Japanese, Korean, Thai) get a font of Windows that can; ""
        // when there is none on this PC (then Undrawable says so before saving).
        public static string FontFor(string text)
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string[] wanted = null;
            foreach (char ch in text ?? "")
            {
                if (ch >= 0x3040 && ch <= 0x30FF) { wanted = new[] { "YuGothB.ttc", "YuGothM.ttc", "meiryob.ttc", "meiryo.ttc", "msgothic.ttc" }; break; }      // kana: Japanese
                if (ch >= 0xAC00 && ch <= 0xD7AF || ch >= 0x1100 && ch <= 0x11FF) { wanted = new[] { "malgunbd.ttf", "malgun.ttf" }; break; }                 // Korean
                if (ch >= 0x4E00 && ch <= 0x9FFF || ch >= 0x3400 && ch <= 0x4DBF) wanted = wanted ?? new[] { "msyhbd.ttc", "msyh.ttc", "simhei.ttf", "YuGothB.ttc" };   // Chinese (or Japanese kanji)
                if (ch >= 0x0E00 && ch <= 0x0E7F) wanted = wanted ?? new[] { "leelawdb.ttf", "LeelaUIb.ttf", "leelawad.ttf", "tahoma.ttf" };                   // Thai
            }
            if (wanted == null) return Font;
            foreach (string name in wanted)
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, name))) return System.IO.Path.Combine(dir, name);
            return "";
        }

        // "" = these words can be drawn in the video; else what to say before saving
        public static string Undrawable(string text)
        {
            return FontFor(text).Length > 0 ? "" : Lang.F("this PC has no font for the letters in \"{0}\": they would show as empty boxes in the video", text.Length > 20 ? text.Substring(0, 20) + "…" : text);
        }

        // The words go to the engine in a small file: no letter of theirs can then be taken for a command.
        static string TextFile(string text)
        {
            string dir = TextDir.Length > 0 ? TextDir : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cutter-text");
            System.IO.Directory.CreateDirectory(dir);
            byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(text.Replace("\r", ""));
            string file = System.IO.Path.Combine(dir, "words-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)).Substring(0, 16) + ".txt");
            if (!System.IO.File.Exists(file)) System.IO.File.WriteAllBytes(file, bytes);
            return file;
        }

        // a path inside a quoted value of a filter
        static string Esc(string path) { return path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'\\''"); }

        // the middle of a thing over the film, along one side of the picture, in pixels: a number, or a sum that follows the time
        static string Travel(Over v, bool across, int side, double at)
        {
            double a = across ? v.X : v.Y, b = across ? v.X2 : v.Y2;
            if (at >= 0)
            {
                double x, y;
                v.Place(at, out x, out y);
                return N(side * (across ? x : y));
            }
            if (!v.Moves) return N(side * a);
            return "(" + N(side * a) + "+(" + N(side * (b - a)) + ")*clip((t-" + N(v.At) + ")/" + N(Math.Max(0.05, v.Len)) + ",0,1))";
        }

        static string DrawText(Over v, int w, int h, double at)
        {
            int size = Math.Max(8, (int)Math.Round(h * v.Size));
            string colour = v.Colour == "black" ? "black" : v.Colour == "yellow" ? "0xFFE14D" : v.Colour == "red" ? "0xFF4D4D" : v.Colour == "cyan" ? "0x4DD8FF" : "white";
            string fontFile = FontFor(v.Text);
            string s = "drawtext=fontfile='" + Esc(fontFile.Length > 0 ? fontFile : Font) + "':textfile='" + Esc(TextFile(v.Text)) + "':expansion=none:fontsize=" + size + ":fontcolor=" + colour
                     + ":borderw=" + Math.Max(1, (int)Math.Round(size * 0.07)) + ":bordercolor=" + (v.Colour == "black" ? "white@0.9" : "black@0.9") + ":line_spacing=" + (int)Math.Round(size * 0.15)
                     + (v.Box ? ":box=1:boxcolor=black@0.55:boxborderw=" + Math.Max(2, (int)Math.Round(size * 0.35)) : "")
                     + ":x='" + Travel(v, true, w, at) + "-text_w/2':y='" + Travel(v, false, h, at) + "-text_h/2'";
            if (at >= 0) return s + ":alpha=" + N(v.Seen(at));
            if (v.Soft)
            {
                string d = N(Math.Max(0.05, Math.Min(0.4, v.Len / 3)));
                s += ":alpha='max(0,min(1,min((t-" + N(v.At) + ")/" + d + ",(" + N(v.At + v.Len) + "-t)/" + d + ")))'";
            }
            return s;
        }

        // Lays everything that goes OVER the film on the picture 'from'. Returns the name of the picture that comes out.
        // 'at' >= 0: for one still picture of that moment. Adds its inputs to 'a' (counted in n) and its steps to 'g'.
        static string LayOver(Project p, List<string> a, List<string> g, ref int n, string from, int w, int h, double fps, double at)
        {
            int o = 0;
            foreach (Over v in p.Overs)
            {
                if (!v.Shows || v.At >= p.Length) continue;
                if (at >= 0 && v.Seen(at) <= 0) continue;
                string next = "[vo" + (o++) + "]", when = at >= 0 ? "" : ":enable='between(t," + N(v.At) + "," + N(v.At + v.Len) + ")'";
                if (v.IsText) g.Add(from + DrawText(v, w, h, at) + when + next);
                else
                {
                    int k = n++;
                    int ow = Math.Max(2, (int)Math.Round(w * v.Size / 2) * 2);
                    string made = "[" + k + ":v:0]scale=" + ow + ":-2:flags=lanczos,format=rgba";
                    if (at >= 0)
                    {
                        a.AddRange(new[] { "-i", v.Path });
                        if (v.Seen(at) < 0.999) made += ",colorchannelmixer=aa=" + N(v.Seen(at));
                    }
                    else
                    {
                        a.AddRange(new[] { "-loop", "1", "-framerate", N(fps), "-t", N(v.Len), "-i", v.Path });
                        if (v.Soft)
                        {
                            double d = Math.Max(0.05, Math.Min(0.4, v.Len / 3));
                            made += ",fade=t=in:st=0:d=" + N(d) + ":alpha=1,fade=t=out:st=" + N(Math.Max(0, v.Len - d)) + ":d=" + N(d) + ":alpha=1";
                        }
                        made += ",setpts=PTS-STARTPTS+" + N(v.At) + "/TB";
                    }
                    g.Add(made + "[op" + k + "]");
                    g.Add(from + "[op" + k + "]overlay=x='" + Travel(v, true, w, at) + "-w/2':y='" + Travel(v, false, h, at) + "-h/2'" + when + (at >= 0 ? "" : ":eof_action=pass") + next);
                }
                from = next;
            }
            return from;
        }

        // Everything after ffmpeg's general switches: the inputs, how they are put together, and the output file.
        // 'card' = "nvenc" / "amf" / "qsv" / "" (who makes the H.264).
        public static List<string> Args(Project p, string outPath, string card = "")
        {
            var a = new List<string>();
            if (p.Clips.Count == 0) throw new Exception(Lang.K("there is nothing on the timeline"));

            bool gif = !p.SoundOnly && Formats.ExtOf(outPath) == "gif";
            if (p.Fast && p.CanBeFast && !gif)
            {
                Clip c = p.Clips[0];
                a.AddRange(new[] { "-ss", N(c.In), "-to", N(c.Out), "-i", c.Path, "-map", "0:v?", "-map", "0:a?", "-map", "0:s?", "-dn", "-c", "copy", "-avoid_negative_ts", "make_zero", outPath });
                return a;
            }

            bool soundOnly = p.SoundOnly;
            int w, h;
            p.Size(out w, out h);
            if (!soundOnly && (w < 2 || h < 2)) throw new Exception(Lang.K("the size of the picture is not known"));
            double fps = p.Fps;
            var g = new List<string>();
            int n = 0, parts = 0;
            var join = "";
            for (int i = 0; i < p.Clips.Count; i++)
            {
                Clip c = p.Clips[i];
                if (c.Length < 0.02) continue;
                if (soundOnly != (c.Kind == ClipKind.Sound)) continue;         // a sound among pictures goes UNDER the film, not into it
                if (c.Gap > 0.02)
                {
                    // nothing there: black, and silence
                    int b = parts++;
                    if (!soundOnly) g.Add("color=c=black:s=" + w + "x" + h + ":r=" + N(fps) + ":d=" + N(c.Gap) + ",format=yuv420p,setsar=1[bv" + b + "]");
                    g.Add("anullsrc=r=48000:cl=stereo,atrim=0:" + N(c.Gap) + "," + SoundShape + "[ba" + b + "]");
                    join += (soundOnly ? "" : "[bv" + b + "]") + "[ba" + b + "]";
                }
                int k = n++;
                parts++;
                if (c.Kind == ClipKind.Picture) a.AddRange(new[] { "-loop", "1", "-framerate", N(fps), "-t", N(c.Out - c.In), "-i", c.Path });
                else a.AddRange(new[] { "-ss", N(c.In), "-t", N(c.Out - c.In), "-i", c.Path });
                if (!soundOnly) g.Add("[" + k + (c.Kind == ClipKind.Video ? ":V:0" : ":v:0") + "]" + PictureChain(c, w, h, fps, p.Fill) + "[v" + k + "]");
                if (c.HasSound) g.Add("[" + k + ":a:0]" + SoundChain(c) + "[a" + k + "]");
                else g.Add("anullsrc=r=48000:cl=stereo,atrim=0:" + N(c.Length) + "," + SoundShape + "[a" + k + "]");
                join += (soundOnly ? "" : "[v" + k + "]") + "[a" + k + "]";
            }
            if (n == 0) throw new Exception(Lang.K("there is nothing to save: every clip is empty"));
            g.Add(join + "concat=n=" + parts + ":v=" + (soundOnly ? "0" : "1") + ":a=1" + (soundOnly ? "[ac]" : "[vc][ac]"));

            // the sounds laid under the film
            string sound = "[ac]";
            var under = p.Sounds.Where(s => s.Length > 0.02 && s.At < p.Length).ToList();
            if (under.Count > 0)
            {
                string mix = "[ac]";
                for (int i = 0; i < under.Count; i++)
                {
                    Sound s = under[i];
                    int k = n++;
                    a.AddRange(new[] { "-ss", N(s.In), "-t", N(s.Length), "-i", s.Path });
                    var f = new List<string> { "asetpts=PTS-STARTPTS" };
                    if (s.Volume != 100) f.Add("volume=" + N(s.Volume / 100.0));
                    if (s.FadeIn > 0) f.Add("afade=t=in:st=0:d=" + N(Math.Min(s.FadeIn, s.Length)));
                    if (s.FadeOut > 0) f.Add("afade=t=out:st=" + N(Math.Max(0, s.Length - s.FadeOut)) + ":d=" + N(Math.Min(s.FadeOut, s.Length)));
                    f.Add(SoundShape);
                    if (s.At > 0.001) f.Add("adelay=" + (long)Math.Round(s.At * 1000) + ":all=1");
                    g.Add("[" + k + ":a:0]" + string.Join(",", f) + "[s" + i + "]");
                    mix += "[s" + i + "]";
                }
                g.Add(mix + "amix=inputs=" + (under.Count + 1) + ":duration=first:normalize=0[am]");
                sound = "[am]";
            }

            string picture = soundOnly ? "" : LayOver(p, a, g, ref n, "[vc]", w, h, fps, -1);

            if (gif)
            {
                // A gif: no sound, its own 256 colours picked from the whole film. A gif that was a gif keeps its size;
                // a film turned into one is brought down to 640 on its long side (a gif of a full-size video is huge).
                string small = "";
                if (!p.GifOnly && Math.Max(w, h) > 640)
                {
                    double k = 640.0 / Math.Max(w, h);
                    small = "scale=" + Math.Max(2, (int)Math.Round(w * k / 2) * 2) + ":" + Math.Max(2, (int)Math.Round(h * k / 2) * 2) + ":flags=lanczos,";
                }
                g.Add(sound + "anullsink");
                g.Add(picture + small + "fps=" + N(Math.Min(fps, p.GifOnly ? 50 : 20)) + ",split[g1][g2];[g1]palettegen=stats_mode=diff[pal];[g2][pal]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle[vg]");
                a.AddRange(new[] { "-filter_complex", string.Join(";", g), "-map", "[vg]", "-an", "-loop", "0", "-t", N(p.Length), outPath });
                return a;
            }

            a.AddRange(new[] { "-filter_complex", string.Join(";", g) });
            if (!soundOnly)
            {
                a.AddRange(new[] { "-map", picture });
                if (card == "nvenc") a.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", "20", "-b:v", "0" });
                else if (card == "amf") a.AddRange(new[] { "-c:v", "h264_amf", "-rc", "cqp", "-qp_i", "20", "-qp_p", "20", "-quality", "balanced" });
                else if (card == "qsv") a.AddRange(new[] { "-c:v", "h264_qsv", "-global_quality", "20", "-preset", "medium" });
                else a.AddRange(new[] { "-c:v", "libx264", "-preset", "fast", "-crf", "18" });
                a.AddRange(new[] { "-pix_fmt", "yuv420p", "-map", sound, "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" });
            }
            else
            {
                a.AddRange(new[] { "-map", sound });
                switch (OutExt(p))
                {
                    case "m4a": a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" }); break;
                    case "ogg": a.AddRange(new[] { "-c:a", "libvorbis", "-q:a", "6" }); break;
                    case "opus": a.AddRange(new[] { "-c:a", "libopus", "-b:a", "128k" }); break;
                    case "wav": a.AddRange(new[] { "-c:a", "pcm_s16le" }); break;
                    case "flac": a.AddRange(new[] { "-c:a", "flac" }); break;
                    default: a.AddRange(new[] { "-c:a", "libmp3lame", "-q:a", "2" }); break;
                }
            }
            a.AddRange(new[] { "-t", N(p.Length), outPath });
            return a;
        }

        // One exact picture of the film at a moment, as it will be saved (looks, frame, what lies over it), for the preview.
        public static List<string> FrameArgs(Project p, double time, string outPng, int maxHeight = 540)
        {
            double into;
            int i = p.ClipAt(time, out into);
            if (p.SoundOnly) throw new Exception(Lang.K("no picture there"));
            bool over = p.Overs.Any(v => v.Shows && v.Seen(time) > 0);
            if (i < 0 && !over) throw new Exception(Lang.K("no picture there"));
            int w, h;
            p.Size(out w, out h);
            if (w < 2 || h < 2) throw new Exception(Lang.K("no picture there"));
            if (h > maxHeight) { w = Math.Max(2, (int)Math.Round(w * (double)maxHeight / h / 2) * 2); h = maxHeight; }
            var a = new List<string>();
            string chain = "";
            if (i >= 0)
            {
                Clip c = p.Clips[i];
                if (c.Kind == ClipKind.Picture) a.AddRange(new[] { "-i", c.Path });
                else a.AddRange(new[] { "-ss", N(Math.Max(c.In, Math.Min(c.Out - 0.03, c.In + into * c.Speed))), "-i", c.Path });
                Clip still = c.Clone();
                still.FadeIn = still.FadeOut = 0;
                still.Speed = 1;
                chain = PictureChain(still, w, h, 25, p.Fill, into).Replace(",fps=25", "");
                if (!over)
                {
                    a.AddRange(new[] { "-vf", chain, "-frames:v", "1", "-update", "1", outPng });
                    return a;
                }
            }
            var g = new List<string>();
            int n = i >= 0 ? 1 : 0;
            if (i >= 0) g.Add("[0:" + (p.Clips[i].Kind == ClipKind.Video ? "V" : "v") + ":0]" + chain + "[b]");
            else g.Add("color=c=black:s=" + w + "x" + h + ":d=1,format=yuv420p[b]");
            string last = LayOver(p, a, g, ref n, "[b]", w, h, 25, time);
            a.AddRange(new[] { "-filter_complex", string.Join(";", g), "-map", last, "-frames:v", "1", "-update", "1", outPng });
            return a;
        }
    }
}

using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace LunaCapture.Imaging;

// Image Lab uses the same preprocessing, inference and alpha recovery. The editor adds light sharpening.
internal static class ModelInference
{
    internal static Pixels Run(string path, Pixels input, int scale, int resolution, Action<int> progress,
        bool lowMemory=false, string? precise=null)
    {
        if(scale is not (1 or 2 or 4)) throw new InvalidDataException("잘못된 배율이에요.");
        Pixels.Bytes(input.W*scale,input.H*scale);
        progress(2);
        if(scale>1) return Improve(path,precise,input,scale,progress);
        using var session=Open(path,lowMemory);
        progress(8);
        return Cut(session,input,resolution,progress);
    }

    static InferenceSession Open(string path,bool lowMemory=false)
    {
        using var options=new SessionOptions {
            IntraOpNumThreads=Math.Clamp(Environment.ProcessorCount/2,1,6),
            InterOpNumThreads=1,
            ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,
            LogSeverityLevel=OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        if(lowMemory)
        {
            // Avoid retaining the largest intermediate feature maps across Swin stages.
            options.EnableCpuMemArena=false;
            options.EnableMemoryPattern=false;
            options.GraphOptimizationLevel=GraphOptimizationLevel.ORT_ENABLE_BASIC;
            options.AddSessionConfigEntry("session.disable_prepacking","1");
        }
        return new InferenceSession(path,options);
    }

    static Pixels Improve(string path,string? precise,Pixels input,int scale,Action<int> progress)
    {
        Pixels Pass(string model,Pixels source,int times,int from,int to)
        {
            using var session=Open(model);
            return Enhance(session,source,times,p=>progress(from+(to-from)*p/100),model==precise);
        }
        int blur=input.BlurFactor();
        progress(8);
        if(blur==1) return Pass(precise ?? path,input,scale,8,99);

        // 모델은 넓게 퍼진 흐림을 원래 부드러운 면으로 본다. 잃는 것이 없는 크기까지 줄여 윤곽을 다시 만든다.
        var small=input.Resize((input.W+blur/2)/blur,(input.H+blur/2)/blur);
        bool enough=4>=blur*scale;
        int first=enough?99:precise==null?30:50, plain=precise==null?first:14;
        var sharp=Pass(path,small,4,8,plain);
        if(precise!=null) sharp=Mix(sharp,Pass(precise,small,4,plain,first));
        sharp=sharp.Resize(enough?input.W*scale:input.W,enough?input.H*scale:input.H);
        if(enough) return KeepTone(KeepAlpha(sharp,input.Resize(sharp.W,sharp.H)),input,8*blur);
        return KeepTone(Pass(path,KeepAlpha(sharp,input),scale,first,99),input,8*blur);
    }

    // 정밀 결과의 질감을 더하되, 눈동자처럼 아주 어두운 곳에는 없던 잔선이 생기지 않게 한다.
    static Pixels Mix(Pixels plain,Pixels detail)
    {
        // 어두운 곳은 넓은 범위의 밝기로 판단한다.
        var tone=plain.Resize(Math.Max(1,plain.W/12),Math.Max(1,plain.H/12)).Resize(plain.W,plain.H).Data;
        for(int i=0;i<plain.Data.Length;i+=4)
        {
            float t=Math.Clamp((.114f*tone[i]+.587f*tone[i+1]+.299f*tone[i+2]-35)/55,0,1);
            t=.6f*t*t*(3-2*t);
            for(int c=0;c<3;c++) plain.Data[i+c]=Pixels.Byte(plain.Data[i+c]*(1-t)+detail.Data[i+c]*t);
        }
        return plain;
    }

    // 작게 줄인 그림에서는 모델이 넓은 면의 밝기와 색을 바꾸기도 하므로 원본의 값으로 되돌린다.
    static Pixels KeepTone(Pixels color,Pixels source,int cell)
    {
        int w=Math.Max(1,source.W/cell), h=Math.Max(1,source.H/cell);
        var want=source.Resize(w,h).Resize(color.W,color.H).Data;
        var have=color.Resize(w,h).Resize(color.W,color.H).Data;
        for(int i=0;i<color.Data.Length;i+=4)
        {
            if(want[i+3]==0) continue;
            for(int c=0;c<3;c++) color.Data[i+c]=Pixels.Byte(color.Data[i+c]+want[i+c]-have[i+c]);
        }
        return color;
    }

    static Pixels KeepAlpha(Pixels color,Pixels source)
    {
        for(int i=0;i<color.Data.Length;i+=4)
        {
            if(color.Data[i+3]==0) Buffer.BlockCopy(source.Data,i,color.Data,i,3);
            color.Data[i+3]=source.Data[i+3];
        }
        return color;
    }

    static float[] Predict(InferenceSession session,float[] data,int w,int h,int channels,int factor)
    {
        var input = new DenseTensor<float>(data,new[]{1,3,h,w});
        var inputs=new[]{NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(),input)};
        using var results=session.Run(inputs,new[]{session.OutputMetadata.Keys.First()});
        var output=results.First().AsTensor<float>();
        if (!output.Dimensions.SequenceEqual(new[]{1,channels,h*factor,w*factor}))
            throw new InvalidDataException("모델의 결과 크기가 맞지 않아요.");
        var values=output.ToArray();
        if (values.Any(v => !float.IsFinite(v))) throw new InvalidDataException("모델의 계산 결과가 올바르지 않아요.");
        return values;
    }

    static Pixels Cut(InferenceSession session,Pixels source,int resolution,Action<int> progress)
    {
        bool bi=resolution>0;
        int n=bi ? resolution : 320, plane=n*n;
        if (!session.InputMetadata.First().Value.Dimensions.SequenceEqual(new[]{1,3,n,n}))
            throw new InvalidDataException("입력 크기와 모델이 맞지 않아요.");
        var small=source.Resize(n,n);
        float[] mean=[.485f,.456f,.406f], std=[.229f,.224f,.225f];
        float divisor=bi ? 255 : 1;
        var tensor=new float[plane*3];
        for(int c=0;c<3;c++)
            for(int i=0;i<plane;i++)
            {
                int pos=i*4;
                float alpha=small.Data[pos+3]/255f;
                float rgb=small.Data[pos+2-c]*alpha+127*(1-alpha);
                tensor[c*plane+i]=rgb;
                if (!bi) divisor=Math.Max(divisor,rgb);
            }
        for(int c=0;c<3;c++)
            for(int i=c*plane;i<(c+1)*plane;i++) tensor[i]=(tensor[i]/divisor-mean[c])/std[c];
        progress(17);
        var scores=Predict(session,tensor,n,n,1,1);
        progress(85);
        float min=bi ? 0 : scores.Min(), range=bi ? 1 : scores.Max()-min;
        if (range<1e-6f) { min=0; range=1; }
        var mask=new byte[plane*4];
        for(int i=0;i<plane;i++)
        {
            float alpha=bi ? 1f/(1+MathF.Exp(-scores[i])) : (scores[i]-min)/range;
            mask[4*i+3]=Pixels.Byte(255*alpha);
        }
        byte[] matte=new Pixels(n,n,mask).Resize(source.W,source.H).Data;
        var output=(byte[])source.Data.Clone();
        for(int i=3;i<output.Length;i+=4)
        {
            output[i]=(byte)((output[i]*matte[i]+127)/255);
            if(output[i]==0)output[i-3]=output[i-2]=output[i-1]=0;
        }
        return new(source.W,source.H,output);
    }

    // Fill hidden edge colors before running RGB-only models, but keep the true alpha separate.
    static byte[] EdgeColors(Pixels p)
    {
        var rgb=p.Data;
        bool found=false;
        for(int i=3;i<rgb.Length;i+=4) if(rgb[i]==0) { found=true;break; }
        if (!found) return rgb;
        rgb=(byte[])rgb.Clone();
        for(int pass=0;pass<4;pass++)
        {
            var prev=(byte[])rgb.Clone();
            for(int y=0;y<p.H;y++) for(int x=0;x<p.W;x++)
            {
                int i=(y*p.W+x)*4;
                if(prev[i+3]!=0) continue;
                int k=x>0 && prev[i-1]!=0 ? i-4 : x<p.W-1 && prev[i+7]!=0 ? i+4 :
                    y>0 && prev[i-p.W*4+3]!=0 ? i-p.W*4 : y<p.H-1 && prev[i+p.W*4+3]!=0 ? i+p.W*4 : -1;
                if(k>=0) Buffer.BlockCopy(prev,k,rgb,i,4);
                else rgb[i]=rgb[i+1]=rgb[i+2]=0;
            }
        }
        return rgb;
    }

    // 경계를 겹칠 수 없을 만큼 얇은 마지막 조각은 앞 조각에 합친다.
    internal static List<(int Start,int End)> Tiles(int size)
    {
        const int block=192, thin=16;
        var tiles=new List<(int,int)>();
        for(int at=0;at<size;)
        {
            int end=size-at<block+thin ? size : at+block;
            tiles.Add((at,end));
            at=end;
        }
        return tiles;
    }

    static Pixels Enhance(InferenceSession session, Pixels p,int scale,Action<int> progress,bool precise)
    {
        // All three networks natively produce 4x. Downsample two-by-two for the 2x comparison.
        // 정밀 모델은 더 넓은 주변을 보므로 조각 경계를 겹쳐 이어 붙인다.
        int pad=precise?32:28, fade=precise?8:0;
        int factor=4/scale, width=p.W*scale;
        byte[] rgb=EdgeColors(p);
        Pixels output=p.Resize(width,p.H*scale);
        var columns=Tiles(p.W);
        var rows=Tiles(p.H);
        int done=0, count=columns.Count*rows.Count;
        foreach(var (top,bottom) in rows)
        foreach(var (left,right) in columns)
        {
            int x0=Math.Max(left-pad,0), y0=Math.Max(top-pad,0);
            int w=Math.Min(p.W,right+pad)-x0, h=Math.Min(p.H,bottom+pad)-y0;
            int plane=w*h;
            var tensor=new float[3*plane];
            for(int y=0;y<h;y++) for(int x=0;x<w;x++)
            {
                int index=((y+y0)*p.W+x+x0)*4;
                for(int c=0;c<3;c++) tensor[c*plane+y*w+x]=rgb[index+2-c]/255f;
            }
            var up=Predict(session,tensor,w,h,3,4);
            int f=fade*scale;
            // 앞서 채운 이웃 조각에서 새 조각으로 넘어가는 비율
            float Ramp(int at,int edge)=>edge==0||at>=edge*scale+f ? 1 : (at-edge*scale+f+.5f)/(2*f);
            int endX=right==p.W?right*scale:right*scale+f, endY=bottom==p.H?bottom*scale:bottom*scale+f;
            for(int y=Math.Max(0,top*scale-f);y<endY;y++) for(int x=Math.Max(0,left*scale-f);x<endX;x++)
            {
                float mix=1;
                if(f>0)
                {
                    float down=Ramp(y,top);
                    mix=down*Ramp(x,left);
                    if(down<1 && right<p.W && x>=right*scale-f)
                    {
                        // 다음 조각이 같은 자리를 덮어도 위쪽 조각의 몫이 줄지 않게 한다.
                        float next=Ramp(x,right);
                        mix=(1-next)*down/(1-next*down);
                    }
                }
                int target=(y*width+x)*4, pos=(y*factor-y0*4)*w*4+x*factor-x0*4;
                for(int c=0;c<3;c++)
                {
                    int i=pos+c*plane*16;
                    float val=factor==1 ? up[i] : .25f*(up[i]+up[i+1]+up[i+w*4]+up[i+w*4+1]);
                    val=Math.Clamp(val,0,1)*255;
                    output.Data[target+2-c]=Pixels.Byte(mix>=1 ? val : output.Data[target+2-c]*(1-mix)+val*mix);
                }
            }
            progress(10+88*++done/count);
        }
        output.Sharpen(scale);
        progress(99);
        return output;
    }
}

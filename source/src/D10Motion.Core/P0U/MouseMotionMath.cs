// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

internal struct GyroVector
{
    internal double X,Y,Z;
    internal GyroVector(double x,double y,double z) { X=x;Y=y;Z=z; }
    internal double Norm { get { return Math.Sqrt(X*X+Y*Y+Z*Z); } }
    internal GyroVector Unit() { return this / Norm; }
    public static GyroVector operator +(GyroVector a,GyroVector b) { return new GyroVector(a.X+b.X,a.Y+b.Y,a.Z+b.Z); }
    public static GyroVector operator -(GyroVector a,GyroVector b) { return new GyroVector(a.X-b.X,a.Y-b.Y,a.Z-b.Z); }
    public static GyroVector operator *(GyroVector a,double b) { return new GyroVector(a.X*b,a.Y*b,a.Z*b); }
    public static GyroVector operator /(GyroVector a,double b) { return a*(1/b); }
    internal static double Dot(GyroVector a,GyroVector b) { return a.X*b.X+a.Y*b.Y+a.Z*b.Z; }
    internal static GyroVector Cross(GyroVector a,GyroVector b) { return new GyroVector(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X); }
}
internal sealed class MouseMotionSettings
{
    internal int Space, Low, BiasMode, VibrationMode;
    internal double MotorTau, ParallelHalfLife;
    internal double Scale, Cut, Relax;
}
internal struct MouseMotionResult
{
    internal GyroVector Rate, Filtered, Gravity, Bias;
    internal int BiasUpdate; // 0 none, 1 gravity, 2 stillness
    internal int HardRejectMask; // physical X=1 Y=2 Z=4
    internal bool MotorWindow, OutputAccepted, OutputPermitted;
    internal bool GyroStick, GravityValid;
    internal int ActivationInputValue;
    internal short StickX, StickY;
    internal double StickVelocityX, StickVelocityY;
    internal double H,V,Dt,RX,RY,VelocityX,VelocityY,AccelerationGain,TemporaryGain;
    internal int DX,DY;
}
internal sealed class MouseMotionMath
{
    private readonly bool wireless;
    private readonly MotionProfile profile;
    internal double TemporaryMultiplier = 1;
    private readonly MouseMotionSettings s;
    private GyroVector bias;
    private readonly BiasWindow biasWindow = new BiasWindow();
    private GyroVector gravity, priorAccel, lastAccepted;
    private readonly MotorFilter motorFilter=new MotorFilter();
    private bool initialized, haveAccel, gravityValid;
    private long last;
    private double rx,ry;

    internal MouseMotionMath(bool wireless, MotionProfile profile, ThreeDimensionalCenterCalibration calibration)
    {
        this.wireless=wireless;
        this.profile=profile;
        s=new MouseMotionSettings { Space=profile.MotionMode == MotionOutputMode.GyroStick ? profile.GyroStickSpace : profile.MouseMotionSpace, Low=2, BiasMode=2, VibrationMode=2,
            MotorTau=.008, ParallelHalfLife=.5, Scale=wireless?12.2:14.6, Cut=profile.MotionMode == MotionOutputMode.GyroStick ? profile.GyroStickLowSpeedCutoff : profile.MouseLowSpeedCutoff, Relax=1.41 };
        bias=new GyroVector(calibration.GyroBiasGx,calibration.GyroBiasGy,calibration.GyroBiasGz);
    }

    private GyroVector Physical(GyroVector v) { return wireless ? new GyroVector(v.X,-v.Z,v.Y) : v; }
    private GyroVector RawAxes(GyroVector v) { return wireless ? new GyroVector(v.X,v.Z,-v.Y) : v; }
    // One non-overlapping causal window, in physical deg/s and calibrated g.
    // Regression of measured gravity is independent of the fused gravity estimate.
    private sealed class BiasWindow
    {
        internal const double Duration=.5;
        private int count;
        private long start;
        private GyroVector sumRate, sumGravity, sumTimeGravity;
        private double sumRate2, sumT, sumT2, sumMag, sumMag2;
        internal void Clear()
        {
            count=0;sumRate=sumGravity=sumTimeGravity=new GyroVector();
            sumRate2=sumT=sumT2=sumMag=sumMag2=0;
        }
        internal int Observe(long qpc, GyroVector rate, GyroVector accel, int mode, double parallelHalfLife, out GyroVector delta)
        {
            delta=new GyroVector();
            double mag=accel.Norm;
            // A gravity observation is meaningful only with plausible acceleration magnitude.
            if(mag<.90 || mag>1.10) { Clear(); return 0; }
            if(count==0) start=qpc;
            double t=(qpc-start)/(double)Stopwatch.Frequency;
            GyroVector g=accel/mag;
            count++;sumRate+=rate;sumRate2+=GyroVector.Dot(rate,rate);
            sumGravity+=g;sumTimeGravity+=g*t;sumT+=t;sumT2+=t*t;
            sumMag+=mag;sumMag2+=mag*mag;
            if(t<Duration) return 0;
            GyroVector mean=sumRate/count, gMean=sumGravity/count;
            double rateStd=Math.Sqrt(Math.Max(0,sumRate2/count-GyroVector.Dot(mean,mean)));
            double magMean=sumMag/count;
            double magStd=Math.Sqrt(Math.Max(0,sumMag2/count-magMean*magMean));
            double denom=sumT2-sumT*sumT/count;
            GyroVector slope=(sumTimeGravity-sumGravity*(sumT/count))/denom;
            GyroVector axis=gMean.Unit();
            // Body-frame gravity obeys dg/dt = -omega cross g.
            GyroVector measured=GyroVector.Cross(slope,axis)*(180/Math.PI);
            Clear();
            // Research values: restrict learning to low, steady motion; not a proof of stillness.
            if(rateStd>.45 || magStd>.02 || mean.Norm>3 || measured.Norm>3) return 0;
            double gain=1-Math.Pow(.5,t/Duration);
            if(mode==2 && measured.Norm<=.25)
            {
                GyroVector parallel=axis*GyroVector.Dot(mean,axis);
                delta=parallelHalfLife==Duration ? mean*gain : (mean-parallel)*gain+parallel*(1-Math.Pow(.5,t/parallelHalfLife));return 2;
            }
            // Only the component perpendicular to gravity is observable by this method.
            delta=(mean-axis*GyroVector.Dot(mean,axis)-measured)*gain;
            return 1;
        }
    }
    internal void ResetOutputInterval()
    {
        initialized=haveAccel=gravityValid=false;
        rx=ry=0;
        lastAccepted=new GyroVector();
        biasWindow.Clear();
        motorFilter.Reset();
    }
    private static GyroVector Rotate(GyroVector v,GyroVector axisAngle)
    {
        double a=axisAngle.Norm;
        if(a==0) return v;
        GyroVector u=axisAngle/a;
        return v*Math.Cos(a)+GyroVector.Cross(u,v)*Math.Sin(a)+u*(GyroVector.Dot(u,v)*(1-Math.Cos(a)));
    }
    internal static void Project(int space,GyroVector g,GyroVector gravity,double relax,out double h,out double v)
    {
        if(space==0) { h=g.Z;v=g.X;return; }
        if(space==1)
        {
            h=GyroVector.Dot(g,gravity);
            GyroVector pitch=GyroVector.Cross(new GyroVector(0,1,0),gravity);
            // Suppress the undefined pitch direction near the vertical-forward singularity.
            v=GyroVector.Dot(g,pitch)/Math.Max(.125,pitch.Norm);
            return;
        }
        double p=g.Y*gravity.Y+g.Z*gravity.Z;
        h=Math.Sign(p)*Math.Min(relax*Math.Abs(p),Math.Sqrt(g.Y*g.Y+g.Z*g.Z));v=g.X;
    }
    internal MouseMotionResult Step(MotionAxes axes, AccelObservation accel, long qpc, bool motorWindow, bool outputPermitted, long resumeQpc)
    {
        MouseMotionResult o=new MouseMotionResult();o.GyroStick=profile.MotionMode == MotionOutputMode.GyroStick;o.MotorWindow=motorWindow;o.OutputPermitted=outputPermitted;
        if (!outputPermitted || last < resumeQpc) rx=ry=0;
        GyroVector a=Physical(new GyroVector(accel.AxG,accel.AyG,accel.AzG));
        GyroVector raw = new GyroVector(axes.Gx,axes.Gy,axes.Gz); double mag=a.Norm;
        if (initialized)
        {
            double elapsed=(qpc-last)/(double)Stopwatch.Frequency;
            if(elapsed<=0 || elapsed>.1) throw new InvalidOperationException("运动报告时间间隔异常，已停止输出；未补算缺失时间。");
        }
        GyroVector rate=Physical(raw-bias)/s.Scale;
        if(motorWindow) biasWindow.Clear();
        else if(s.BiasMode!=0)
        {
            GyroVector delta;
            o.BiasUpdate=biasWindow.Observe(qpc,rate,a,s.BiasMode,s.ParallelHalfLife,out delta);
            if(o.BiasUpdate!=0)
            {
                bias+=RawAxes(delta)*s.Scale;
                lastAccepted-=delta;
                rate=Physical(raw-bias)/s.Scale;
            }
        }
        o.Bias=bias;o.Rate=rate;
        // R9 hard rejection only: no waiting for trajectory confirmation.
        GyroVector accepted=o.Rate;
        if(Math.Abs(accepted.X)>600) { accepted.X=lastAccepted.X;o.HardRejectMask|=1; }
        if(Math.Abs(accepted.Y)>600) { accepted.Y=lastAccepted.Y;o.HardRejectMask|=2; }
        if(Math.Abs(accepted.Z)>600) { accepted.Z=lastAccepted.Z;o.HardRejectMask|=4; }
        lastAccepted=accepted;
        GyroVector gyro=accepted;
        double filterDt=initialized?(qpc-last)/(double)Stopwatch.Frequency:0;
        gyro=motorFilter.Step(gyro,filterDt,motorWindow,s.VibrationMode,s.MotorTau);
        o.Filtered=gyro;
        bool accept=mag>=.55 && mag<=1.60;
        if(!initialized)
        {
            if(s.Space!=0 && !accept) return o;
            gravity=accept?a.Unit():new GyroVector(0,0,1); initialized=true; last=qpc; o.Gravity=gravity;
            gravityValid=accept; o.GravityValid=gravityValid;
            if(accept) {priorAccel=gravity;haveAccel=true;} return o;
        }
        long previousQpc=last;
        double dt=(qpc-last)/(double)Stopwatch.Frequency;last=qpc;
        o.Dt=dt;
        // R9 gravity-only equivalent: body prediction by inverse rotation, then accelerometer correction.
        gravity=Rotate(gravity,gyro*(-Math.PI/180*dt)).Unit();
        if(mag>0)
        {
            GyroVector measured=a.Unit();
            bool jump=haveAccel && GyroVector.Dot(priorAccel,measured)<Math.Cos(20*Math.PI/180) && GyroVector.Dot(measured,gravity)<Math.Cos(15*Math.PI/180);
            if (profile.AngleBindings.HasOutput() && accept && !gravityValid) { gravity=measured; gravityValid=true; }
            else if(accept && !jump) gravity=Rotate(gravity,GyroVector.Cross(measured,gravity)*(-dt/.20)).Unit();
            priorAccel=measured;haveAccel=true;
        }
        o.Gravity=gravity; o.GravityValid=gravityValid;
        double n=gyro.Norm;
        if(s.Low==1 && n<s.Cut) gyro=new GyroVector();
        if(s.Low==2 && s.Cut>0) gyro=gyro*MouseResponseMapping.LowSpeedFactor(n,s.Cut);
        Project(s.Space,gyro,gravity,s.Relax,out o.H,out o.V);
        // Right turn is -Z; raising shoulders is +X, screen up is negative Y.
        if (!outputPermitted || previousQpc < resumeQpc) return o;
        if (o.GyroStick)
        {
            var demand = GyroStickResponseMapping.VelocityDemand(profile, o.H, o.V, TemporaryMultiplier);
            o.StickVelocityX = demand.X;
            o.StickVelocityY = demand.Y;
            var mapped = GyroStickResponseMapping.FromVelocity(profile, demand.X, demand.Y);
            o.StickX = GyroStickResponseMapping.ToAxis(mapped.X);
            o.StickY = GyroStickResponseMapping.ToAxis(mapped.Y);
            o.AccelerationGain = demand.Gain;
            o.TemporaryGain = TemporaryMultiplier;
            return o;
        }
        (o.VelocityX,o.VelocityY,o.AccelerationGain) = MouseResponseMapping.Map(profile,o.H,o.V,TemporaryMultiplier);
        o.TemporaryGain=TemporaryMultiplier;
        rx+=o.VelocityX*dt; ry+=o.VelocityY*dt;
        o.DX=(int)Math.Truncate(rx);o.DY=(int)Math.Truncate(ry);
        rx-=o.DX;ry-=o.DY;o.RX=rx;o.RY=ry;return o;
    }
}
internal sealed class MotorAxisFilter
{
    private readonly AdaptiveMotorInterferenceCanceller periodic=new();
    private readonly MotionVibrationGuard vibration=new(new MotionProfile());
    private double low1,low2;
    internal void Reset(double seed)
    {
        periodic.Reset();vibration.Reset(seed);low1=low2=seed;
    }
    internal double Step(double rate,double dt,int mode,double tau)
    {
        if(dt<=0) return low2;
        double clean=rate;
        if(mode>=2)
        {
            double d=Math.Min(dt,.025);
            MotorCancellationResult motor=periodic.Update(rate,d,mode==3);
            clean=vibration.Update(motor.CleanRateDps,d,motor.MotionReferenceDps,true).LeadRate;
        }
        double alpha=dt/(tau+dt);
        low1+=alpha*(clean-low1);low2+=alpha*(low1-low2);
        return low2;
    }
}
internal sealed class MotorFilter
{
    private readonly MotorAxisFilter x=new MotorAxisFilter(),y=new MotorAxisFilter(),z=new MotorAxisFilter();
    private GyroVector lastNormal;
    private bool active;
    internal void Reset() { active=false;lastNormal=new GyroVector(); }
    internal GyroVector Step(GyroVector rate,double dt,bool motor,int mode,double tau)
    {
        if(!motor || mode==0) { active=false;lastNormal=rate;return rate; }
        if(!active) { x.Reset(lastNormal.X);y.Reset(lastNormal.Y);z.Reset(lastNormal.Z);active=true; }
        return new GyroVector(x.Step(rate.X,dt,mode,tau),y.Step(rate.Y,dt,mode,tau),z.Step(rate.Z,dt,mode,tau));
    }
}


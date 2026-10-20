using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

// The capsule's size (FvpCapsuleFit / FvpCapsuleSizer), outside Unity. A body in hand-made and random poses, an "estimator" that reports it
// every 100 ms, a capsule that is redrawn 60 times a second. The question: is the body inside the capsule that is drawn, at EVERY frame?
//
// "Inside" is not asked of the code under test: it is checked here with two predicates written from the solids themselves (the unit capsule
// or cylinder mesh scaled by (R/0.5, sy, R/0.5), and Unity's capsule collider as a distance to a segment), against a full circle of 360
// points per ball, not the five the fit uses.
static class FitSim
{
    static int fails;
    static void Check(string name, bool ok, string detail)
    {
        Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}: {detail}");
        if (!ok) fails++;
    }

    // ---------------------------------------------------------------- the solids, from their definitions
    // Unity's built-in capsule mesh: radius 0.5, height 2, centred, axis Y. Scaled by (R / 0.5, sy, R / 0.5).
    static bool InMesh(FvpCapsuleFit.Shape s, double x, double y, FvpCapsuleFit.Solid solid = FvpCapsuleFit.Solid.Capsule)
    {
        double sy = s.HalfHeight, R = s.radius;
        if (solid != FvpCapsuleFit.Solid.Capsule)                    // Unity's cylinder mesh: radius 0.5, height 2, flat caps, scaled the same way
            return Math.Abs(y - s.Centre) <= sy + 1e-9 && x <= R + 1e-9;
        double xl = x * 0.5 / R, yl = (y - s.Centre) / sy;           // back to the unit mesh
        if (Math.Abs(yl) <= 0.5) return xl <= 0.5 + 1e-9;
        return (Math.Abs(yl) - 0.5) * (Math.Abs(yl) - 0.5) + xl * xl <= 0.25 + 1e-9;
    }

    // Unity's CapsuleCollider (radius 0.5, height 2, Y) under that scale: radius R, height 2 sy, but never under 2 R (then it is a sphere).
    static bool InCollider(FvpCapsuleFit.Shape s, double x, double y)
    {
        double sy = s.HalfHeight, R = s.radius, u = Math.Abs(y - s.Centre);
        double h = Math.Max(0.0, sy - R);
        double d = Math.Sqrt(x * x + Math.Max(0.0, u - h) * Math.Max(0.0, u - h));
        return d <= R + 1e-9;
    }

    // Is the whole ball (radius r + extra, at horizontal distance x from the axis, height y) inside both solids? A full circle of points.
    static bool BallInside(FvpCapsuleFit.Shape s, double x, double y, double r, out double worst, FvpCapsuleFit.Solid solid = FvpCapsuleFit.Solid.Capsule)
    {
        worst = 0.0;
        bool ok = true;
        for (int i = 0; i < 360; i++)
        {
            double a = i * Math.PI / 180.0;
            double px = Math.Abs(x + r * Math.Cos(a)), py = y + r * Math.Sin(a);
            if (!(InMesh(s, px, py, solid) && (solid == FvpCapsuleFit.Solid.CylinderMeshOnly || InCollider(s, px, py))))
            {
                ok = false;
                // how far this point is outside, measured as the extra radius that would take it in
                worst = Math.Max(worst, 1.0);
            }
        }
        return ok;
    }

    // ---------------------------------------------------------------- bodies
    // Floor at y = -0.4 (the scene's: the authored capsule is 1.656 m tall from -0.4 to 1.256).
    const float Floor = -0.4f;
    static readonly FvpCapsuleFit.Shape Authored = new FvpCapsuleFit.Shape { bottom = -0.4f, top = 1.256f, radius = 0.5f };

    sealed class Body
    {
        public readonly Vector3[] j = new Vector3[15];
        public Vector2 Axis => new Vector2((j[0].x + j[2].x + j[3].x + j[9].x + j[6].x + j[12].x) / 6f, (j[0].z + j[2].z + j[3].z + j[9].z + j[6].z + j[12].z) / 6f);
        public Body Moved(float dx, float dz) { var b = new Body(); for (int i = 0; i < 15; i++) b.j[i] = j[i] + new Vector3(dx, 0, dz); return b; }
    }

    // Panoptic-15 from a torso axis, a lateral axis and limb directions. Lengths in metres, a 1.75 m person.
    static Body Make(Vector3 hip, Vector3 spine, Vector3 lateral, Vector3 armL, Vector3 foreL, Vector3 armR, Vector3 foreR,
                     Vector3 thighL, Vector3 shankL, Vector3 thighR, Vector3 shankR, Vector3 headDir)
    {
        var b = new Body();
        spine = spine.normalized; lateral = lateral.normalized;
        b.j[2] = hip;
        b.j[0] = hip + spine * 0.55f;
        b.j[1] = b.j[0] + headDir.normalized * 0.20f;
        b.j[3] = b.j[0] + lateral * 0.19f; b.j[9] = b.j[0] - lateral * 0.19f;
        b.j[4] = b.j[3] + armL.normalized * 0.30f; b.j[5] = b.j[4] + foreL.normalized * 0.26f;
        b.j[10] = b.j[9] + armR.normalized * 0.30f; b.j[11] = b.j[10] + foreR.normalized * 0.26f;
        b.j[6] = hip + lateral * 0.10f; b.j[12] = hip - lateral * 0.10f;
        b.j[7] = b.j[6] + thighL.normalized * 0.43f; b.j[8] = b.j[7] + shankL.normalized * 0.43f;
        b.j[13] = b.j[12] + thighR.normalized * 0.43f; b.j[14] = b.j[13] + shankR.normalized * 0.43f;
        return b;
    }

    // Put the body on the floor: its lowest joint's centre is 8 cm above it (an ankle).
    static Body OnFloor(Body b, float x = 0f, float z = 0f)
    {
        float lowest = b.j.Min(p => p.y);
        var o = new Body();
        for (int i = 0; i < 15; i++) o.j[i] = b.j[i] + new Vector3(x, Floor + 0.08f - lowest, z);
        return o;
    }

    static readonly Vector3 Up = Vector3.up, Down = Vector3.down, L = Vector3.right, F = Vector3.forward;

    static Body Standing() => OnFloor(Make(new Vector3(0, 0.95f, 0), Up, L, Down, Down, Down, Down, Down, Down, Down, Down, F * 0.4f + Up));
    static Body TPose() => OnFloor(Make(new Vector3(0, 0.95f, 0), Up, L, L, L, -L, -L, Down, Down, Down, Down, F * 0.4f + Up));
    static Body HandUp() => OnFloor(Make(new Vector3(0, 0.95f, 0), Up, L, Up, Up, Down, Down, Down, Down, Down, Down, F * 0.4f + Up));
    static Body ReachForward() => OnFloor(Make(new Vector3(0, 0.95f, 0), Up, L, F, F, Down, Down, Down, Down, Down, Down, F * 0.4f + Up));
    static Body ReachSideHigh() => OnFloor(Make(new Vector3(0, 0.95f, 0), Up, L, L + Up * 0.7f, L + Up, Down, Down, Down, Down, Down, Down, F * 0.4f + Up));
    // seated on a chair: thighs forward, shanks down, hands on the knees
    static Body Sitting() => OnFloor(Make(new Vector3(0, 0.50f, 0), Up, L, Down + F * 0.6f, F * 0.5f + Down * 0.5f, Down + F * 0.6f, F * 0.5f + Down * 0.5f, F, Down, F, Down, F * 0.3f + Up));
    static Body SittingLegsOut() => OnFloor(Make(new Vector3(0, 0.50f, 0), Up, L, Down + F * 0.6f, F * 0.5f + Down * 0.5f, Down + F * 0.6f, F * 0.5f + Down * 0.5f, F, F + Down * 0.2f, F, F + Down * 0.2f, F * 0.3f + Up));
    static Body Crouching() => OnFloor(Make(new Vector3(0, 0.45f, -0.05f), Up + F * 0.4f, L, F, F, F, F, F + Up * 0.3f, Down + F * -0.3f, F + Up * 0.3f, Down + F * -0.3f, F * 0.5f + Up));
    static Body Lying() => OnFloor(Make(new Vector3(0, 0.1f, 0), F, L, L, L, -L, -L, -F, -F, -F, -F, Up));
    static Body Bowing() => OnFloor(Make(new Vector3(0, 0.95f, 0), F + Up * 0.15f, L, Down + F * 0.2f, Down + F * 0.2f, Down + F * 0.2f, Down + F * 0.2f, Down, Down, Down, Down, F + Down * 0.3f));

    static readonly System.Random rnd = new System.Random(2024);
    static double Gauss() { double u1 = 1.0 - rnd.NextDouble(), u2 = rnd.NextDouble(); return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2); }
    static Vector3 RandomDir()
    {
        while (true)
        {
            var v = new Vector3((float)rnd.NextDouble() * 2 - 1, (float)rnd.NextDouble() * 2 - 1, (float)rnd.NextDouble() * 2 - 1);
            if (v.sqrMagnitude > 0.05f && v.sqrMagnitude <= 1f) return v.normalized;
        }
    }

    // The engine's Quaternion / Slerp are native calls, which a stand-alone program does not have: two rotations by hand.
    static Vector3 RotX(Vector3 v, float deg) { float c = Mathf.Cos(deg * Mathf.Deg2Rad), s = Mathf.Sin(deg * Mathf.Deg2Rad); return new Vector3(v.x, c * v.y - s * v.z, s * v.y + c * v.z); }
    static Vector3 RotY(Vector3 v, float deg) { float c = Mathf.Cos(deg * Mathf.Deg2Rad), s = Mathf.Sin(deg * Mathf.Deg2Rad); return new Vector3(c * v.x + s * v.z, v.y, -s * v.x + c * v.z); }
    static float AngleDeg(Vector3 a, Vector3 b) => Mathf.Acos(Mathf.Clamp(Vector3.Dot(a.normalized, b.normalized), -1f, 1f)) * Mathf.Rad2Deg;

    // Any pose a person could be in, and a few they could not: the torso tilted anywhere up to lying down, any yaw, the arms and legs in any direction.
    static Body Random()
    {
        float tilt = (float)(rnd.NextDouble() * rnd.NextDouble() * 90.0), yaw = (float)(rnd.NextDouble() * 360.0);
        Vector3 spine = RotY(RotX(Up, tilt), yaw);
        Vector3 lateral = RotY(L, yaw);
        Vector3 forward = RotY(F, yaw);
        Vector3 Limb(Vector3 around, float maxDeg) { Vector3 d = RandomDir(); return AngleDeg(d, around) <= maxDeg ? d : (around + d).normalized; }
        Vector3 aL = RandomDir(), aR = RandomDir();
        Vector3 fL = Limb(aL, 130), fR = Limb(aR, 130);
        Vector3 tL = Limb(-spine, 110), tR = Limb(-spine, 110);
        Vector3 sL = Limb(tL, 110), sR = Limb(tR, 110);
        float hy = 0.1f + (float)rnd.NextDouble() * 0.9f;
        return OnFloor(Make(new Vector3(0, hy, 0), spine, lateral, aL, fL, aR, fR, tL, sL, tR, sR, spine + forward * 0.4f));
    }

    // ---------------------------------------------------------------- running a sizer
    static FvpCapsuleSizer NewSizer(float shrink = 0.5f, bool followBottom = false)
        => NewSizerAt(Authored, shrink, followBottom);

    static FvpCapsuleSizer NewSizerAt(FvpCapsuleFit.Shape authored, float shrink, bool followBottom, FvpCapsuleFit.Solid solid = FvpCapsuleFit.Solid.Capsule)
    {
        var s = new FvpCapsuleSizer { shrinkSeconds = shrink, followBottom = followBottom, solid = solid };
        s.Reset(authored);
        return s;
    }

    // Is every ball of the body (the real radii, no margin) inside the sizer's current capsule, the axis being at `axis`?
    static bool Contained(FvpCapsuleSizer s, Body b, Vector2 axis, out int ball)
    {
        ball = -1;
        for (int i = 0; i < 15; i++)
        {
            double x = Math.Sqrt((b.j[i].x - axis.x) * (b.j[i].x - axis.x) + (b.j[i].z - axis.y) * (b.j[i].z - axis.y));
            if (!BallInside(s.Current, x, b.j[i].y, FvpCapsuleFit.JointRadius[i], out _, s.solid)) { ball = i; return false; }
        }
        return true;
    }

    static void Settle(FvpCapsuleSizer s, Body b, float seconds = 4f)
    {
        s.Observe(b.j, null, b.Axis, 0f);
        for (float t = 0; t < seconds; t += 1f / 60f) s.Step(true, 1f / 60f);
    }

    static float Height(FvpCapsuleSizer s) => s.Current.top - s.Current.bottom;

    static void Main()
    {
        Console.WriteLine("Capsule fit scenarios (FvpCapsuleFit / FvpCapsuleSizer)\n");

        // ------------------------------------------------------------------ A: the poses, one by one
        Console.WriteLine("A. hand-made poses: the whole body is inside the capsule once it has settled (floor at -0.40, authored capsule -0.40 .. 1.26, R 0.50)");
        var named = new (string name, Body body)[]
        {
            ("standing, arms down", Standing()), ("T-pose", TPose()), ("one hand straight up", HandUp()), ("reaching forward", ReachForward()),
            ("reaching out and up", ReachSideHigh()), ("sitting on a chair", Sitting()), ("sitting, legs out", SittingLegsOut()),
            ("crouching", Crouching()), ("lying on the floor", Lying()), ("bowing", Bowing()),
        };
        var size = new Dictionary<string, (float radius, float top, float bottom, float height)>();
        foreach (var (name, body) in named)
        {
            var s = NewSizer();
            Settle(s, body);
            bool ok = Contained(s, body, body.Axis, out int ball);
            float handUp = body.j.Max(p => p.y);
            size[name] = (s.Current.radius, s.Current.top, s.Current.bottom, Height(s));
            Check($"{name,-22}", ok && !s.Clamped,
                $"R {s.Current.radius:F2} m, tips {s.Current.bottom:F2} .. {s.Current.top:F2} (head/hand at {handUp:F2}){(ok ? "" : ", NOT inside: joint " + ball)}{(s.Clamped ? ", clamped" : "")}");
        }

        // ------------------------------------------------------------------ B: smaller when sitting
        Console.WriteLine("\nB. smaller when sitting or crouching, bigger with an arm out");
        {
            var st = size["standing, arms down"]; var si = size["sitting on a chair"]; var cr = size["crouching"]; var tp = size["T-pose"]; var hu = size["one hand straight up"];
            Check("sitting: the top is at least 40 cm lower than standing", st.top - si.top >= 0.40f, $"{st.top:F2} -> {si.top:F2} m ({(st.top - si.top) * 100:F0} cm lower)");
            Check("crouching: the top is lower than sitting's... and than standing's by 60 cm", st.top - cr.top >= 0.60f, $"{st.top:F2} -> {cr.top:F2} m");
            Check("a hand straight up raises the top above the head's", hu.top > st.top + 0.35f, $"{hu.top:F2} vs {st.top:F2} m");
            Check("T-pose: the radius covers the arm span (0.19 + 0.56 + hand 0.14 = 0.89 m at least)", tp.radius >= 0.89f, $"R {tp.radius:F2} m");
            Check("standing, arms down: about the authored size (R within 0.35 .. 0.65 m)", st.radius >= 0.35f && st.radius <= 0.65f, $"R {st.radius:F2} m");
            Check("the lower tip stays where it was authored (or lower): the capsule stands on the floor", named.All(n => size[n.name].bottom <= Authored.bottom + 1e-4f), $"tips {size.Values.Min(v => v.bottom):F2} .. {size.Values.Max(v => v.bottom):F2}");
        }

        // ------------------------------------------------------------------ C: random poses, every frame
        Console.WriteLine("\nC. 4000 random poses, an estimate every 100 ms; the capsule is redrawn at 60 fps with a 0.5 s shrink; the body must be inside at EVERY frame");
        {
            var s = NewSizer();
            int frames = 0, bad = 0, clamped = 0, poses = 4000, worstBall = -1;
            float maxR = 0, sumR = 0, maxTop = 0;
            Body b = null;
            var timer = Stopwatch.StartNew();
            double observeMs = 0, stepMs = 0;
            for (int p = 0; p < poses; p++)
            {
                b = Random().Moved((float)rnd.NextDouble() * 4 - 2, (float)rnd.NextDouble() * 4 - 2);
                var t0 = Stopwatch.GetTimestamp();
                s.Observe(b.j, null, b.Axis, p * 0.1f);
                observeMs += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                for (int f = 0; f < 6; f++)                                    // 100 ms of frames at 60 fps (the sixth is the next estimate's)
                {
                    var t1 = Stopwatch.GetTimestamp();
                    s.Step(true, 1f / 60f);
                    stepMs += (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;
                    frames++;
                    if (s.Clamped) { clamped++; continue; }
                    if (!Contained(s, b, b.Axis, out int ball)) { bad++; worstBall = ball; }
                }
                maxR = Math.Max(maxR, s.Current.radius); sumR += s.Current.radius; maxTop = Math.Max(maxTop, s.Current.top);
            }
            Check("the body was inside in every frame", bad == 0, $"{bad} of {frames - clamped} frames outside{(bad > 0 ? " (joint " + worstBall + ")" : "")}; {clamped} frames skipped because the pose needs more than the maximum radius");
            Console.WriteLine($"     radius mean {sumR / poses:F2} m, max {maxR:F2} m; highest top {maxTop:F2} m; cost per estimate {observeMs / poses * 1000:F0} us, per frame {stepMs / frames * 1000:F1} us");
            Check("cheap: under 0.25 ms per estimate and 0.05 ms per frame", observeMs / poses < 0.25 && stepMs / frames < 0.05, $"{observeMs / poses:F3} / {stepMs / frames:F4} ms");
        }

        // ------------------------------------------------------------------ D: grows at once, shrinks slowly
        Console.WriteLine("\nD. the capsule grows in the frame a hand goes up, and shrinks over the shrink time when it comes down");
        {
            var s = NewSizer();
            Settle(s, Standing());
            float topStanding = s.Current.top, rStanding = s.Current.radius;
            Body up = HandUp();
            s.Observe(up.j, null, up.Axis, 10f);
            s.Step(true, 1f / 60f);
            Check("the first frame after the estimate already holds the raised hand", Contained(s, up, up.Axis, out int ball), $"top {topStanding:F2} -> {s.Current.top:F2} m");
            for (int i = 0; i < 120; i++) s.Step(true, 1f / 60f);
            float topUp = s.Current.top;
            Body down = Standing();
            s.Observe(down.j, null, down.Axis, 12f);
            s.Step(true, 1f / 60f);
            float afterOne = s.Current.top;
            for (int i = 0; i < 30; i++) s.Step(true, 1f / 60f);              // half a second
            float afterHalf = s.Current.top;
            for (int i = 0; i < 240; i++) s.Step(true, 1f / 60f);
            float afterLong = s.Current.top;
            Check("one frame after the hand came down the capsule has barely moved", topUp - afterOne < 0.15f * (topUp - topStanding), $"{topUp:F2} -> {afterOne:F2} m");
            Check("after one shrink time it has covered about 63 % of the way (40 .. 80 %)", (topUp - afterHalf) / (topUp - topStanding) > 0.40f && (topUp - afterHalf) / (topUp - topStanding) < 0.80f,
                $"{(topUp - afterHalf) / (topUp - topStanding) * 100:F0} %");
            Check("and after 5 s it is back to the standing size", Math.Abs(afterLong - topStanding) < 0.02f, $"{afterLong:F3} vs {topStanding:F3} m");
        }

        // ------------------------------------------------------------------ E: a joint the model drops
        Console.WriteLine("\nE. a wrist the model stops reporting keeps its place for a second, and is then forgotten");
        {
            var s = NewSizer(shrink: 0.05f);
            Body t = TPose();
            Settle(s, t, 0.5f);
            float rT = s.Current.radius;
            var valid = Enumerable.Repeat(true, 15).ToArray(); valid[5] = false; valid[11] = false;
            Body arms = Standing();
            s.Observe(arms.j, valid, arms.Axis, 0.4f);                        // both wrists missing: they were at 0.75 m in the last estimate that had them (t = 0)
            for (int i = 0; i < 30; i++) s.Step(true, 1f / 60f);
            float rHeld = s.Current.radius;
            s.Observe(arms.j, valid, arms.Axis, 0.9f);
            for (int i = 0; i < 30; i++) s.Step(true, 1f / 60f);
            float rHeld2 = s.Current.radius;
            s.Observe(arms.j, valid, arms.Axis, 1.6f);                        // 1.6 s after they were seen
            for (int i = 0; i < 120; i++) s.Step(true, 1f / 60f);
            float rGone = s.Current.radius;
            Check("0.4 s and 0.9 s after the wrists vanished, the capsule still covers where they were", rHeld > 0.8f && rHeld2 > 0.8f, $"R {rT:F2} -> {rHeld:F2} / {rHeld2:F2} m");
            Check("after more than a second without them it has shrunk to the rest of the body", rGone < 0.65f, $"R {rGone:F2} m");
        }

        // ------------------------------------------------------------------ F: the limits
        Console.WriteLine("\nF. an estimate with a joint far away (a ghost limb) cannot make the capsule huge");
        {
            var s = NewSizer();
            Body b = Standing();
            b.j[5] = b.j[5] + new Vector3(3.5f, 0, 0);                        // a wrist 3.5 m off
            Settle(s, b, 1f);
            Check("capped at the maximum radius, and flagged", Math.Abs(s.Current.radius - s.maxRadius) < 1e-3f && s.Clamped, $"R {s.Current.radius:F2} m, clamped {s.Clamped}");
            Body ok = Standing();
            s.Observe(ok.j, null, ok.Axis, 5f);
            for (int i = 0; i < 300; i++) s.Step(true, 1f / 60f);
            Check("the next sane estimate takes it back, unflagged", s.Current.radius < 0.65f && !s.Clamped, $"R {s.Current.radius:F2} m, clamped {s.Clamped}");
        }

        // ------------------------------------------------------------------ G: the bottom
        Console.WriteLine("\nG. the lower tip");
        {
            var s = NewSizer(followBottom: false);
            Body j = Standing().Moved(0, 0);
            for (int i = 0; i < 15; i++) j.j[i] += Vector3.up * 0.6f;         // a person standing on a 60 cm platform
            Settle(s, j, 1f);
            Check("not following the bottom: the tip stays on the floor, the body is inside", Math.Abs(s.Current.bottom - Authored.bottom) < 0.25f && Contained(s, j, j.Axis, out _), $"bottom {s.Current.bottom:F2}");
            var f = NewSizer(followBottom: true);
            Settle(f, j, 1f);
            Check("following the bottom: the tip rises with the feet, and the capsule is shorter", f.Current.bottom > Authored.bottom + 0.2f && Height(f) < Height(s) - 0.25f && Contained(f, j, j.Axis, out _),
                $"bottom {f.Current.bottom:F2}, height {Height(f):F2} vs {Height(s):F2} m");
            var low = NewSizer(followBottom: false);
            Body deep = Standing();
            for (int i = 0; i < 15; i++) deep.j[i] += Vector3.down * 0.5f;    // lower than the authored tip (a pit)
            Settle(low, deep, 1f);
            Check("a body lower than the authored tip still gets inside", low.Current.bottom < Authored.bottom && Contained(low, deep, deep.Axis, out _), $"bottom {low.Current.bottom:F2}");
        }

        // ------------------------------------------------------------------ H: nobody there
        Console.WriteLine("\nH. nobody followed: back to the authored size");
        {
            var s = NewSizer();
            Settle(s, TPose());
            for (int i = 0; i < 400; i++) s.Step(false, 1f / 60f);
            var c = s.Current;
            Check("authored again after a few seconds", Math.Abs(c.radius - Authored.radius) < 0.01f && Math.Abs(c.top - Authored.top) < 0.01f && Math.Abs(c.bottom - Authored.bottom) < 0.01f,
                $"R {c.radius:F2}, tips {c.bottom:F2} .. {c.top:F2}");
        }

        // ------------------------------------------------------------------ I: another capsule (a scene with different authoring)
        Console.WriteLine("\nI. a capsule authored differently (R 0.8, tips 0 .. 2.4) is fitted the same way");
        {
            var s = NewSizerAt(new FvpCapsuleFit.Shape { bottom = 0f, top = 2.4f, radius = 0.8f }, 0.5f, false);
            Body b = Standing(); for (int i = 0; i < 15; i++) b.j[i] += Vector3.up * (0.4f);
            Settle(s, b);
            Check("shrinks to the person, body inside", Contained(s, b, b.Axis, out _) && s.Current.top < 2.2f && s.Current.radius < 0.7f, $"R {s.Current.radius:F2}, tips {s.Current.bottom:F2} .. {s.Current.top:F2}");
        }

        // ------------------------------------------------------------------ K: only the skeleton decides
        Console.WriteLine("\nK. the size is a function of the skeleton alone: the same joints give the same capsule whatever the capsule was authored as");
        {
            var authoredAs = new[]
            {
                Authored,
                new FvpCapsuleFit.Shape { bottom = 5f, top = 9f, radius = 3f },        // somewhere else entirely, enormous
                new FvpCapsuleFit.Shape { bottom = -3f, top = -2.9f, radius = 0.05f },  // below the floor, tiny
            };
            double worstDiff = 0.0; string worstPose = "";
            foreach (var (name, body) in named)
            {
                var shapes = new List<FvpCapsuleFit.Shape>();
                foreach (var a in authoredAs)
                {
                    var s = NewSizerAt(a, 0.5f, true);                                  // Fit Bottom on: both tips from the skeleton
                    Settle(s, body, 10f);
                    shapes.Add(s.Current);
                }
                double d = 0.0;
                for (int i = 1; i < shapes.Count; i++)
                    d = Math.Max(d, Math.Max(Math.Abs(shapes[i].radius - shapes[0].radius), Math.Max(Math.Abs(shapes[i].top - shapes[0].top), Math.Abs(shapes[i].bottom - shapes[0].bottom))));
                if (d > worstDiff) { worstDiff = d; worstPose = name; }
            }
            Check("three capsules authored very differently end up the same for every pose", worstDiff < 1e-3, $"worst difference {worstDiff * 1000:F3} mm ({(worstDiff > 0 ? worstPose : "none")})");

            // and the history: a person who was in a T-pose a moment ago, one who was sitting, one never seen: the same standing body gives the same capsule after the shrink time has passed
            var ends = new List<FvpCapsuleFit.Shape>();
            foreach (var before in new Body[] { TPose(), Sitting(), null })
            {
                var s = NewSizerAt(Authored, 0.5f, true);
                if (before != null) Settle(s, before, 1f);
                Settle(s, Standing(), 10f);
                ends.Add(s.Current);
            }
            double h = Math.Max(Math.Abs(ends[0].top - ends[2].top), Math.Max(Math.Abs(ends[1].top - ends[2].top), Math.Max(Math.Abs(ends[0].radius - ends[2].radius), Math.Abs(ends[1].radius - ends[2].radius))));
            Check("... and whatever pose came before (once the shrink time has passed)", h < 1e-3, $"worst difference {h * 1000:F3} mm");
        }

        // ------------------------------------------------------------------ L: a cylinder (CylinderOperatorPete)
        Console.WriteLine("\nL. the same fit for a CYLINDER (Unity's cylinder mesh, flat caps, with its inscribed CapsuleCollider, or the mesh alone)");
        {
            // authored like the scene's: scale (1, 1.9, 0.95) at y 1.48: tips -0.42 .. 3.38, radius 0.5
            var authoredCyl = new FvpCapsuleFit.Shape { bottom = -0.418f, top = 3.385f, radius = 0.5f };
            const FvpCapsuleFit.Solid Both = FvpCapsuleFit.Solid.Cylinder, Mesh = FvpCapsuleFit.Solid.CylinderMeshOnly;
            var cyl = new Dictionary<string, FvpCapsuleFit.Shape>();
            var cylMesh = new Dictionary<string, FvpCapsuleFit.Shape>();
            Console.WriteLine($"     {"pose",-22} {"capsule R / tips",-24} {"cylinder + collider",-24} {"cylinder, mesh only",-24}");
            bool allInside = true; string first = "";
            foreach (var (name, body) in named)
            {
                var sb = NewSizerAt(authoredCyl, 0.5f, true, Both); Settle(sb, body);
                var sm = NewSizerAt(authoredCyl, 0.5f, true, Mesh); Settle(sm, body);
                var sc = NewSizerAt(authoredCyl, 0.5f, true); Settle(sc, body);
                cyl[name] = sb.Current; cylMesh[name] = sm.Current;
                bool ok = Contained(sb, body, body.Axis, out _) && Contained(sm, body, body.Axis, out _) && !sb.Clamped && !sm.Clamped;
                if (!ok && allInside) first = name;
                allInside &= ok;
                string F(FvpCapsuleFit.Shape q) => $"{q.radius:F2} / {q.bottom:F2}..{q.top:F2}";
                Console.WriteLine($"     {name,-22} {F(sc.Current),-24} {F(sb.Current),-24} {F(sm.Current),-24}");
            }
            Check("every hand-made pose: the whole body is inside the cylinder (mesh and collider; mesh alone)", allInside, allInside ? "all 10 poses, both ways" : "first failure: " + first);

            // the cylinder is never bigger than the capsule that holds the same body, and the mesh alone never bigger than with the collider
            double Vol(FvpCapsuleFit.Shape q) => q.radius * q.radius * (q.top - q.bottom);
            bool order = true; string worst = "";
            foreach (var (name, body) in named)
            {
                var sc = NewSizerAt(authoredCyl, 0.5f, true); Settle(sc, body);
                if (!(Vol(cylMesh[name]) <= Vol(cyl[name]) * 1.0005 && Vol(cyl[name]) <= Vol(sc.Current) * 1.0005)) { order = false; worst = name; }
            }
            Check("volume: cylinder mesh alone <= cylinder with collider <= capsule, in every pose", order, order ? "" : "violated for " + worst);
            Check("the flat caps pay off with a hand up and out: the mesh-only cylinder is lower than the capsule's top",
                cylMesh["reaching out and up"].top < size["reaching out and up"].top - 0.05f, $"{cylMesh["reaching out and up"].top:F2} vs {size["reaching out and up"].top:F2} m");
            Check("T-pose: the radius covers the arm span, as for the capsule (0.89 m)", cyl["T-pose"].radius >= 0.89f && cylMesh["T-pose"].radius >= 0.89f, $"R {cyl["T-pose"].radius:F2} / {cylMesh["T-pose"].radius:F2} m");
            Check("sitting: the top is at least 40 cm lower than standing, like the capsule", cyl["standing, arms down"].top - cyl["sitting on a chair"].top >= 0.40f,
                $"{cyl["standing, arms down"].top:F2} -> {cyl["sitting on a chair"].top:F2} m");

            // the mesh-only cylinder is the bounding cylinder of the balls: closed form, written here and not asked of the code
            {
                Body b = ReachSideHigh();
                var sm = NewSizerAt(authoredCyl, 0.5f, true, Mesh); Settle(sm, b);
                double reach = 0, hi = double.MinValue, lo = double.MaxValue, circ = 1.0 / Math.Cos(22.5 * Math.PI / 180.0);
                Vector2 ax = b.Axis;
                for (int i = 0; i < 15; i++)
                {
                    double x = Math.Sqrt((b.j[i].x - ax.x) * (b.j[i].x - ax.x) + (b.j[i].z - ax.y) * (b.j[i].z - ax.y)), rr = (FvpCapsuleFit.JointRadius[i] + sm.margin) * circ;
                    reach = Math.Max(reach, x + rr); hi = Math.Max(hi, b.j[i].y + rr); lo = Math.Min(lo, b.j[i].y - rr);
                }
                double dR = Math.Abs(sm.Current.radius - reach), dT = Math.Abs(sm.Current.top - (hi + 2 * FvpCapsuleFit.TipClearance)), dB = Math.Abs(sm.Current.bottom - (lo - 2 * FvpCapsuleFit.TipClearance));
                Check("mesh alone, a hand out and up: exactly the bounding cylinder of the joints' reach + margin", dR < 2e-3 && dT < 2e-3 && dB < 2e-3,
                    $"R {sm.Current.radius:F3} vs {reach:F3}, top {sm.Current.top:F3} vs {hi + 2 * FvpCapsuleFit.TipClearance:F3}, bottom {sm.Current.bottom:F3} vs {lo - 2 * FvpCapsuleFit.TipClearance:F3}");
            }

            // random poses, every frame, both ways; and the radius is no bigger than the body needs (3.5 cm of room: the five-point ring is 8 % wide)
            foreach (var solid in new[] { Both, Mesh })
            {
                var s = NewSizerAt(authoredCyl, 0.5f, true, solid);
                int frames = 0, bad = 0, clamped = 0;
                double sumR = 0;
                for (int p = 0; p < 2000; p++)
                {
                    Body b = Random().Moved((float)rnd.NextDouble() * 4 - 2, (float)rnd.NextDouble() * 4 - 2);
                    s.Observe(b.j, null, b.Axis, p * 0.1f);
                    for (int f = 0; f < 6; f++)
                    {
                        s.Step(true, 1f / 60f);
                        frames++;
                        if (s.Clamped) { clamped++; continue; }
                        if (!Contained(s, b, b.Axis, out _)) bad++;
                    }
                    sumR += s.Current.radius;
                }
                string label = solid == Both ? "with collider" : "mesh alone";
                Check($"2000 random poses, {label}: the body was inside at every frame", bad == 0, $"{bad} of {frames - clamped} frames outside; {clamped} skipped (more than the maximum radius); mean radius {sumR / 2000:F2} m");

                // not oversized, once settled (while it shrinks it is meant to be bigger than the target): with the same tips, 3.5 cm less radius
                // (the five-point ring is up to 8 % of a ball wider than the ball) lets a ball, with its margin, out
                int loose = 0, tested = 0;
                for (int p = 0; p < 300; p++)
                {
                    Body b = Random();
                    var t = NewSizerAt(authoredCyl, 0.5f, true, solid);
                    Settle(t, b, 5f);
                    if (t.Clamped || t.Current.radius <= t.minRadius + 0.04f) continue;
                    tested++;
                    var smaller = t.Current; smaller.radius -= 0.035f;
                    bool anyOut = false;
                    for (int i = 0; i < 15 && !anyOut; i++)
                    {
                        double x = Math.Sqrt((b.j[i].x - b.Axis.x) * (b.j[i].x - b.Axis.x) + (b.j[i].z - b.Axis.y) * (b.j[i].z - b.Axis.y));
                        if (!BallInside(smaller, x, b.j[i].y, FvpCapsuleFit.JointRadius[i] + t.margin, out _, solid)) anyOut = true;
                    }
                    if (!anyOut) loose++;
                }
                Check($"300 random poses settled, {label}: not oversized (3.5 cm less radius lets a ball out)", loose == 0, $"{loose} of {tested} fitted shapes had room to spare");
            }

            // only the skeleton decides: three cylinders authored very differently, and a different history, end up the same
            {
                var authoredAs = new[]
                {
                    authoredCyl,
                    new FvpCapsuleFit.Shape { bottom = 5f, top = 9f, radius = 3f },
                    new FvpCapsuleFit.Shape { bottom = -3f, top = -2.9f, radius = 0.05f },
                };
                double worstDiff = 0.0; string worstPose = "";
                foreach (var solid in new[] { Both, Mesh })
                    foreach (var (name, body) in named)
                    {
                        var shapes = new List<FvpCapsuleFit.Shape>();
                        foreach (var a in authoredAs) { var s = NewSizerAt(a, 0.5f, true, solid); Settle(s, body, 10f); shapes.Add(s.Current); }
                        double d = 0.0;
                        for (int i = 1; i < shapes.Count; i++)
                            d = Math.Max(d, Math.Max(Math.Abs(shapes[i].radius - shapes[0].radius), Math.Max(Math.Abs(shapes[i].top - shapes[0].top), Math.Abs(shapes[i].bottom - shapes[0].bottom))));
                        if (d > worstDiff) { worstDiff = d; worstPose = name; }
                    }
                Check("only the skeleton decides: three cylinders authored very differently end up the same, both ways", worstDiff < 1e-3, $"worst difference {worstDiff * 1000:F3} mm ({(worstDiff > 0 ? worstPose : "none")})");
                var ends = new List<FvpCapsuleFit.Shape>();
                foreach (var before in new Body[] { TPose(), Sitting(), null })
                {
                    var s = NewSizerAt(authoredCyl, 0.5f, true, Both);
                    if (before != null) Settle(s, before, 1f);
                    Settle(s, Standing(), 10f);
                    ends.Add(s.Current);
                }
                double h = Math.Max(Math.Abs(ends[0].top - ends[2].top), Math.Max(Math.Abs(ends[1].top - ends[2].top), Math.Max(Math.Abs(ends[0].radius - ends[2].radius), Math.Abs(ends[1].radius - ends[2].radius))));
                Check("... and whatever pose came before (once the shrink time has passed)", h < 1e-3, $"worst difference {h * 1000:F3} mm");
            }

            // nobody followed: back to the cylinder as authored; grows at once, shrinks slowly
            {
                var s = NewSizerAt(authoredCyl, 0.5f, true, Both);
                Settle(s, TPose());
                for (int i = 0; i < 400; i++) s.Step(false, 1f / 60f);
                var c = s.Current;
                Check("nobody followed: the authored cylinder again", Math.Abs(c.radius - authoredCyl.radius) < 0.01f && Math.Abs(c.top - authoredCyl.top) < 0.01f && Math.Abs(c.bottom - authoredCyl.bottom) < 0.01f, $"R {c.radius:F2}, tips {c.bottom:F2} .. {c.top:F2}");
                var g = NewSizerAt(authoredCyl, 0.5f, true, Both);
                Settle(g, Standing());
                Body up = HandUp();
                g.Observe(up.j, null, up.Axis, 10f);
                g.Step(true, 1f / 60f);
                Check("a hand going up is inside the cylinder in the very next frame", Contained(g, up, up.Axis, out _), $"top {g.Current.top:F2} m");
            }

            // changing the solid while it runs (the Inspector's tick box) refits at once
            {
                var s = NewSizerAt(authoredCyl, 0f, true, Both);
                Body b = ReachSideHigh();
                s.Observe(b.j, null, b.Axis, 0f); s.Step(true, 1f / 60f);
                double both = Vol(s.Current);
                s.solid = Mesh; s.Step(true, 1f / 60f);
                for (int i = 0; i < 10; i++) s.Step(true, 1f / 60f);
                Check("switching to mesh-only while running gives the smaller cylinder", Vol(s.Current) < both * 0.98 && Contained(s, b, b.Axis, out _), $"volume {both:F2} -> {Vol(s.Current):F2} m3");
            }
        }

        // ------------------------------------------------------------------ M: a cylinder whose height does not change, only its radius
        Console.WriteLine("\nM. CylinderOperatorPete as the user wants it: the height and the place on the floor stay as authored, only the RADIUS follows the skeleton");
        {
            var authoredCyl = new FvpCapsuleFit.Shape { bottom = -0.418f, top = 3.385f, radius = 0.5f };      // the scene's: floor at -0.40
            const FvpCapsuleFit.Solid Mesh = FvpCapsuleFit.Solid.CylinderMeshOnly, Both = FvpCapsuleFit.Solid.Cylinder;
            FvpCapsuleSizer Fixed(FvpCapsuleFit.Shape authored, FvpCapsuleFit.Solid solid, float shrink = 0.5f)
            {
                var z = new FvpCapsuleSizer { shrinkSeconds = shrink, followBottom = true, solid = solid, fixedHeight = true };
                z.Reset(authored);
                return z;
            }
            // the parts of every ball that are between the tips (an ankle's reach goes under the floor: that is not a place a radius could take in)
            bool ContainedBetweenTips(FvpCapsuleSizer z, Body b, Vector2 axis)
            {
                for (int i = 0; i < 15; i++)
                {
                    double x = Math.Sqrt((b.j[i].x - axis.x) * (b.j[i].x - axis.x) + (b.j[i].z - axis.y) * (b.j[i].z - axis.y)), r = FvpCapsuleFit.JointRadius[i];
                    for (int a = 0; a < 360; a++)
                    {
                        double px = Math.Abs(x + r * Math.Cos(a * Math.PI / 180.0)), py = b.j[i].y + r * Math.Sin(a * Math.PI / 180.0);
                        if (py < z.Current.bottom + 1e-6 || py > z.Current.top - 1e-6) continue;
                        if (!(InMesh(z.Current, px, py, z.solid) && (z.solid == Mesh || InCollider(z.Current, px, py)))) return false;
                    }
                }
                return true;
            }

            Console.WriteLine($"     {"pose",-22} {"R, mesh only",-14} {"R, + collider",-14} {"R, free height",-16}");
            bool tipsStay = true, inside = true, noOutside = true; string firstBad = "";
            var rMesh = new Dictionary<string, float>(); var rBoth = new Dictionary<string, float>(); var rFree = new Dictionary<string, float>();
            foreach (var (name, body) in named)
            {
                var sm = Fixed(authoredCyl, Mesh); Settle(sm, body);
                var sb = Fixed(authoredCyl, Both); Settle(sb, body);
                var sf = NewSizerAt(authoredCyl, 0.5f, true, Mesh); Settle(sf, body);
                rMesh[name] = sm.Current.radius; rBoth[name] = sb.Current.radius; rFree[name] = sf.Current.radius;
                tipsStay &= sm.Current.top == authoredCyl.top && sm.Current.bottom == authoredCyl.bottom && sb.Current.top == authoredCyl.top && sb.Current.bottom == authoredCyl.bottom;
                bool ok = ContainedBetweenTips(sm, body, body.Axis) && !sm.Clamped;
                if (!ok && inside) firstBad = name;
                inside &= ok;
                noOutside &= !sm.Outside && !sb.Outside;
                Console.WriteLine($"     {name,-22} {sm.Current.radius,-14:F2} {sb.Current.radius,-14:F2} {sf.Current.radius,-16:F2}");
            }
            Check("every pose: the tips are exactly the authored ones (height and place on the floor never change)", tipsStay, "top 3.385, bottom -0.418, in every pose, both solids");
            Check("every pose: everything of the body that is between the tips is inside the cylinder", inside, inside ? "all 10 poses" : "first failure: " + firstBad);
            Check("no joint of any pose is above or below the authored cylinder", noOutside, "");
            Check("T-pose: the radius covers the arm span (0.89 m)", rMesh["T-pose"] >= 0.89f, $"R {rMesh["T-pose"]:F2} m");
            Check("a hand straight up does NOT change the cylinder (radius as for standing)", Math.Abs(rMesh["one hand straight up"] - rMesh["standing, arms down"]) < 0.02f, $"{rMesh["standing, arms down"]:F2} -> {rMesh["one hand straight up"]:F2} m");
            Check("sitting with the legs out widens it, as it widens the free-height one", rMesh["sitting, legs out"] > 1.0f, $"R {rMesh["sitting, legs out"]:F2} m");
            Check("the radius is the same as the free-height cylinder's whenever the tips don't matter (mesh alone: within 1 cm in every pose)",
                named.All(n => Math.Abs(rMesh[n.name] - rFree[n.name]) < 0.01f), string.Join(", ", named.Select(n => $"{rMesh[n.name]:F2}/{rFree[n.name]:F2}")));
            Check("the collider (an inscribed capsule, rounded at the floor-level tip) is NOT asked for when the height is fixed: it would blow the radius up with the feet",
                rBoth["standing, arms down"] > rMesh["standing, arms down"] + 0.2f && rBoth["sitting on a chair"] >= 1.4f,
                $"if it were: standing {rBoth["standing, arms down"]:F2} m instead of {rMesh["standing, arms down"]:F2}, sitting {rBoth["sitting on a chair"]:F2} m (the maximum) instead of {rMesh["sitting on a chair"]:F2}");

            // closed form for the mesh alone: the farthest joint's reach + margin (a ring point at the joint's own height), at least the minimum radius
            {
                Body b = ReachSideHigh();
                var sm = Fixed(authoredCyl, Mesh); Settle(sm, b);
                double reach = 0, circ = 1.0 / Math.Cos(22.5 * Math.PI / 180.0);
                for (int i = 0; i < 15; i++)
                {
                    double x = Math.Sqrt((b.j[i].x - b.Axis.x) * (b.j[i].x - b.Axis.x) + (b.j[i].z - b.Axis.y) * (b.j[i].z - b.Axis.y));
                    reach = Math.Max(reach, x + (FvpCapsuleFit.JointRadius[i] + sm.margin) * circ);
                }
                Check("mesh alone: the radius is the farthest joint's distance from the axis + its reach + margin (closed form)", Math.Abs(sm.Current.radius - Math.Max(reach, sm.minRadius)) < 2e-3, $"R {sm.Current.radius:F3} vs {reach:F3}");
            }

            // random poses, every frame: inside, tips never move, and the radius is no bigger than needed
            foreach (var solid in new[] { Mesh })
            {
                var z = Fixed(authoredCyl, solid);
                int frames = 0, bad = 0, clamped = 0; bool moved = false; double sumR = 0;
                for (int p = 0; p < 2000; p++)
                {
                    Body b = Random().Moved((float)rnd.NextDouble() * 4 - 2, (float)rnd.NextDouble() * 4 - 2);
                    z.Observe(b.j, null, b.Axis, p * 0.1f);
                    for (int f = 0; f < 6; f++)
                    {
                        z.Step(true, 1f / 60f);
                        frames++;
                        if (z.Current.top != authoredCyl.top || z.Current.bottom != authoredCyl.bottom) moved = true;
                        if (z.Clamped) { clamped++; continue; }
                        if (!ContainedBetweenTips(z, b, b.Axis)) bad++;
                    }
                    sumR += z.Current.radius;
                }
                string label = solid == Mesh ? "mesh alone" : "with collider";
                Check($"2000 random poses, {label}: inside at every frame, the tips never moved", bad == 0 && !moved, $"{bad} of {frames - clamped} frames outside; tips moved: {moved}; {clamped} skipped (more than the maximum radius); mean radius {sumR / 2000:F2} m");

                int loose = 0, tested = 0;
                for (int p = 0; p < 300; p++)
                {
                    Body b = Random();
                    var t = Fixed(authoredCyl, solid); Settle(t, b, 5f);
                    if (t.Clamped || t.Current.radius <= t.minRadius + 0.04f) continue;
                    tested++;
                    var smaller = t.Current; smaller.radius -= 0.035f;
                    bool anyOut = false;
                    for (int i = 0; i < 15 && !anyOut; i++)
                    {
                        double x = Math.Sqrt((b.j[i].x - b.Axis.x) * (b.j[i].x - b.Axis.x) + (b.j[i].z - b.Axis.y) * (b.j[i].z - b.Axis.y)), r = FvpCapsuleFit.JointRadius[i] + t.margin;
                        for (int a = 0; a < 360 && !anyOut; a++)
                        {
                            double px = Math.Abs(x + r * Math.Cos(a * Math.PI / 180.0)), py = b.j[i].y + r * Math.Sin(a * Math.PI / 180.0);
                            if (py < smaller.bottom + 1e-6 || py > smaller.top - 1e-6) continue;
                            if (!(InMesh(smaller, px, py, solid) && (solid == Mesh || InCollider(smaller, px, py)))) anyOut = true;
                        }
                    }
                    if (!anyOut) loose++;
                }
                Check($"300 random poses settled, {label}: not oversized (3.5 cm less radius lets a ball out)", loose == 0, $"{loose} of {tested} fitted radii had room to spare");
            }

            // only the skeleton decides the radius: whatever the radius was authored as, the same joints give the same radius
            {
                double worstDiff = 0.0; string worstPose = "";
                foreach (var (name, body) in named)
                {
                    var radii = new List<float>();
                    foreach (float authoredR in new[] { 0.5f, 3f, 0.05f })
                    {
                        var z = Fixed(new FvpCapsuleFit.Shape { bottom = authoredCyl.bottom, top = authoredCyl.top, radius = authoredR }, Mesh);
                        Settle(z, body, 10f);
                        radii.Add(z.Current.radius);
                    }
                    double d = Math.Max(Math.Abs(radii[1] - radii[0]), Math.Abs(radii[2] - radii[0]));
                    if (d > worstDiff) { worstDiff = d; worstPose = name; }
                }
                Check("only the skeleton decides the radius: authored as 0.5, 3 or 0.05 m, the same joints give the same radius", worstDiff < 1e-3, $"worst difference {worstDiff * 1000:F3} mm ({(worstDiff > 0 ? worstPose : "none")})");
            }

            // a joint above the cylinder cannot be helped by a radius; it is flagged, the radius stays sane
            {
                var z = Fixed(authoredCyl, Mesh);
                Body b = Standing();
                for (int i = 0; i < 15; i++) b.j[i] += Vector3.up * 3.2f;                 // 3.2 m up: head and arms over the top tip
                Settle(z, b, 1f);
                Check("a person above the cylinder's top is flagged (Outside) and the radius stays finite", z.Outside && !float.IsNaN(z.Current.radius) && z.Current.radius <= z.maxRadius, $"outside {z.Outside}, R {z.Current.radius:F2}");
            }

            // nobody followed: back to the authored radius
            {
                var z = Fixed(authoredCyl, Mesh);
                Settle(z, TPose());
                for (int i = 0; i < 400; i++) z.Step(false, 1f / 60f);
                Check("nobody followed: the authored radius again", Math.Abs(z.Current.radius - authoredCyl.radius) < 0.01f && z.Current.top == authoredCyl.top, $"R {z.Current.radius:F2}");
            }
        }

        // ------------------------------------------------------------------ J: a person standing still, an estimator with noise
        Console.WriteLine("\nJ. standing still for 30 s, an estimate every 100 ms with 3 cm of noise on every joint; then the same with a wrist 20 cm off in 1 estimate of 20");
        foreach (bool spikes in new[] { false, true })
        {
            var s = NewSizer();
            Body still = Standing();
            var r = new List<float>(); var top = new List<float>();
            int bad = 0, frames = 0;
            for (int p = 0; p < 300; p++)
            {
                Body n = new Body();
                for (int i = 0; i < 15; i++)
                    n.j[i] = still.j[i] + new Vector3((float)(0.03 * Gauss()), (float)(0.03 * Gauss()), (float)(0.03 * Gauss()));
                if (spikes && p % 20 == 7) n.j[5] += new Vector3(0.20f, 0.05f, 0f);
                s.Observe(n.j, null, n.Axis, p * 0.1f);
                for (int f = 0; f < 6; f++)
                {
                    s.Step(true, 1f / 60f);
                    if (p >= 30) { r.Add(s.Current.radius); top.Add(s.Current.top); }
                    frames++;
                    if (!Contained(s, n, n.Axis, out _)) bad++;
                }
            }
            r.Sort(); top.Sort();
            float rMed = r[r.Count / 2], rP95 = r[(int)(r.Count * 0.95)], tMed = top[top.Count / 2], tP95 = top[(int)(top.Count * 0.95)];
            Console.WriteLine($"     {(spikes ? "with spikes   " : "noise only   ")} radius {r[0]:F2} .. {r[r.Count - 1]:F2} m (median {rMed:F2}), top {top[0]:F2} .. {top[top.Count - 1]:F2} m (median {tMed:F2})");
            Check($"{(spikes ? "with spikes" : "noise only")}: the noisy estimate itself is always inside", bad == 0, $"{bad} of {frames} frames outside");
            float limitR = spikes ? 0.15f : 0.08f, limitT = spikes ? 0.15f : 0.08f;
            Check($"{(spikes ? "with spikes" : "noise only")}: radius and top stay within {limitR * 100:F0} cm of their medians 95 % of the time", rP95 - rMed < limitR && tP95 - tMed < limitT,
                $"p95 - median: radius {(rP95 - rMed) * 100:F1} cm, top {(tP95 - tMed) * 100:F1} cm");
        }

        Console.WriteLine($"\n{(fails == 0 ? "ALL PASSED" : fails + " FAILED")}");
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}

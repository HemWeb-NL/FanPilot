using System;

namespace FanPilot
{
    /// <summary>
    /// Tuning derived from the Silence (0) ↔ Performance (100) preference.
    /// Silence: lets components run warmer (still well below their limits), keeps fans slow,
    ///          ramps gently and ignores small temperature wiggles so fan noise stays steady.
    /// Performance: aims for low temperatures, reacts fast, and spins fans up as soon as
    ///          CPU/GPU load rises — before the heat arrives — to keep boost clocks high.
    /// </summary>
    public sealed class ProfileParams
    {
        public float IdleTemp;        // at/below this the fan sits at its floor
        public float TargetTemp;      // temperature the optimizer tries to hold under load
        public float CriticalTemp;    // at/above this: 100% immediately
        public float FloorDuty;       // minimum duty in automatic mode
        public float DutyAtTarget;    // curve duty when exactly at target
        public float AnticipationGain;// extra duty (%) when load is high (feed-forward)
        public float Alpha;           // temperature smoothing (EMA) per second
        public float RampUpPerSec;    // max duty increase per second
        public float RampDownPerSec;  // max duty decrease per second
        public float Deadband;        // ignore duty changes smaller than this (%)
        public float IntegralGain;    // adaptive trim gain (% per °C per second)
        public float IntegralMin;     // how far below the curve the trim may go
        public float IntegralMax;     // how far above the curve the trim may go
        public bool CapAtSaturation;  // don't spin past the point where RPM stops increasing

        public static ProfileParams For(int preference, bool gpu, float criticalTemp)
        {
            float p = Clamp(preference / 100f, 0f, 1f);
            var r = new ProfileParams();
            r.CriticalTemp = criticalTemp;
            r.IdleTemp = Lerp(50f, 40f, p);
            r.TargetTemp = gpu ? Lerp(78f, 65f, p) : Lerp(80f, 64f, p);
            // never aim closer than 8 °C to the critical point
            r.TargetTemp = Math.Min(r.TargetTemp, criticalTemp - 8f);
            r.IdleTemp = Math.Min(r.IdleTemp, r.TargetTemp - 10f);
            r.FloorDuty = Lerp(20f, 35f, p);
            r.DutyAtTarget = Lerp(48f, 75f, p);
            r.AnticipationGain = Lerp(0f, 22f, p);
            r.Alpha = Lerp(0.10f, 0.35f, p);
            r.RampUpPerSec = Lerp(2.5f, 12f, p);
            r.RampDownPerSec = Lerp(0.8f, 3f, p);
            r.Deadband = Lerp(4f, 1.5f, p);
            r.IntegralGain = Lerp(0.12f, 0.35f, p);
            r.IntegralMin = Lerp(-25f, 0f, p);
            r.IntegralMax = 35f;
            r.CapAtSaturation = p < 0.75f;
            return r;
        }

        internal static float Lerp(float a, float b, float t) { return a + (b - a) * t; }
        internal static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }

    /// <summary>Inputs for one heat source (CPU or GPU) for one control tick.</summary>
    public struct SourceInput
    {
        public float? Temp;
        public float? Load;       // %
        public bool Throttling;   // clocks dropping under load at high temperature
    }

    /// <summary>
    /// Computes how much airflow one heat source wants.
    /// curve(smoothed temp) + load feed-forward + adaptive trim (integral) that slowly finds the
    /// lowest duty able to hold the target temperature (silence) or pushes below target (performance).
    /// </summary>
    public sealed class SourceController
    {
        private float? _ema;
        private float _integral;

        public float SmoothedTemp { get { return _ema ?? 0f; } }
        public float Trim { get { return _integral; } }

        public void Reset()
        {
            _ema = null;
            _integral = 0f;
        }

        /// <returns>Desired duty 0..100, or null when the source has no temperature.</returns>
        public float? Compute(SourceInput input, ProfileParams p, float dtSec, out bool emergency, float? aiDuty = null)
        {
            emergency = false;
            if (!input.Temp.HasValue || input.Temp.Value <= 0f || input.Temp.Value > 150f)
                return null;

            float t = input.Temp.Value;
            // Respond instantly to rising heat above target, smooth everything else.
            float alpha = ProfileParams.Clamp(p.Alpha * dtSec, 0.02f, 1f);
            if (_ema.HasValue && t > _ema.Value && t > p.TargetTemp) alpha = Math.Min(1f, alpha * 2.5f);
            _ema = _ema.HasValue ? _ema.Value + (t - _ema.Value) * alpha : t;
            float ts = _ema.Value;

            if (t >= p.CriticalTemp)
            {
                emergency = true;
                _integral = Math.Max(_integral, 0f);
                return 100f;
            }

            float duty;
            if (aiDuty.HasValue)
            {
                // Learned thermal model: start from the lowest speed predicted to hold the target at this load,
                // then correct for whatever the model got wrong (proportional on overshoot + slow trim).
                float err = ts - p.TargetTemp;
                _integral += p.IntegralGain * 0.5f * err * dtSec;
                _integral = ProfileParams.Clamp(_integral, -15f, 25f);
                duty = aiDuty.Value + 1.5f * Math.Max(0f, err) + _integral;
                duty = Math.Max(duty, p.FloorDuty);
                if (input.Throttling) { duty = Math.Max(duty, 85f); emergency = true; }
                return ProfileParams.Clamp(duty, 0f, 100f);
            }

            duty = Curve(ts, p);

            // Feed-forward: heavy load means heat is coming — act before temperature climbs.
            if (input.Load.HasValue && ts > p.IdleTemp)
            {
                float loadFactor = ProfileParams.Clamp((input.Load.Value - 50f) / 50f, 0f, 1f);
                duty += p.AnticipationGain * loadFactor;
            }

            // Adaptive trim: integrate the error around the target temperature.
            float error = ts - p.TargetTemp;
            if (ts > p.IdleTemp && error > 0f)
            {
                _integral += p.IntegralGain * error * dtSec;
            }
            else if (ts > p.IdleTemp && error > -8f)
            {
                // Near the target: slowly look for the lowest duty that still holds it
                // (wind down at half speed so the fan doesn't "breathe").
                _integral += p.IntegralGain * 0.5f * error * dtSec;
            }
            else
            {
                // Far below target or idle: forget the trim gradually instead of
                // slowing the fan while heat may be building.
                _integral *= (float)Math.Pow(0.97, dtSec);
            }
            _integral = ProfileParams.Clamp(_integral, p.IntegralMin, p.IntegralMax);
            duty += _integral;

            if (input.Throttling)
            {
                duty = Math.Max(duty, 85f);
                emergency = true;
            }

            return ProfileParams.Clamp(duty, 0f, 100f);
        }

        /// <summary>Piecewise curve: floor → (target, DutyAtTarget) → 100% just below critical.</summary>
        public static float Curve(float temp, ProfileParams p)
        {
            if (temp <= p.IdleTemp) return p.FloorDuty;
            if (temp <= p.TargetTemp)
            {
                float k = (temp - p.IdleTemp) / Math.Max(1f, p.TargetTemp - p.IdleTemp);
                k = k * k * (3f - 2f * k); // smoothstep: flat near idle, gentle into target
                return ProfileParams.Lerp(p.FloorDuty, p.DutyAtTarget, k);
            }
            float fullAt = p.CriticalTemp - 3f;
            if (temp >= fullAt) return 100f;
            float k2 = (temp - p.TargetTemp) / Math.Max(1f, fullAt - p.TargetTemp);
            return ProfileParams.Lerp(p.DutyAtTarget, 100f, k2);
        }
    }

    /// <summary>Per-fan state: one controller per heat source plus output smoothing.</summary>
    public sealed class FanControllerState
    {
        // One controller per heat source this fan follows (each CPU package / GPU has its own
        // smoothing and adaptive trim), keyed by the device's identifier.
        private readonly System.Collections.Generic.Dictionary<string, SourceController> _sources =
            new System.Collections.Generic.Dictionary<string, SourceController>();
        public float? Output;       // duty currently commanded (after ramp limiting)
        public float LastDesired;

        public SourceController Source(string deviceId)
        {
            SourceController c;
            if (!_sources.TryGetValue(deviceId, out c))
            {
                c = new SourceController();
                _sources[deviceId] = c;
            }
            return c;
        }

        /// <summary>Drops controllers for devices this fan no longer follows.</summary>
        public void Retain(System.Collections.Generic.ICollection<string> deviceIds)
        {
            var stale = new System.Collections.Generic.List<string>();
            foreach (string k in _sources.Keys) if (!deviceIds.Contains(k)) stale.Add(k);
            foreach (string k in stale) _sources.Remove(k);
        }

        public void Reset()
        {
            _sources.Clear();
            Output = null;
        }

        /// <summary>
        /// Rate-limits and dead-bands the desired duty, then applies the fan's own limits.
        /// </summary>
        public float Step(float desired, ProfileParams p, float dtSec, bool emergency,
                          float minDuty, float saturationDuty, float hwMin, float hwMax)
        {
            LastDesired = desired;
            float current = Output ?? desired;

            float next;
            if (emergency)
            {
                next = Math.Max(current, desired); // jump up immediately, never slow down in emergency
            }
            else if (Math.Abs(desired - current) < p.Deadband && desired > minDuty + 0.5f && desired < 99.5f)
            {
                next = current; // small wiggle: keep the fan sound steady
            }
            else if (desired > current)
            {
                next = Math.Min(desired, current + p.RampUpPerSec * dtSec);
            }
            else
            {
                next = Math.Max(desired, current - p.RampDownPerSec * dtSec);
            }

            // Fan-specific limits learned during calibration.
            if (!emergency && p.CapAtSaturation && saturationDuty > minDuty + 5f && saturationDuty < 100f)
                next = Math.Min(next, saturationDuty);
            next = Math.Max(next, minDuty);
            next = ProfileParams.Clamp(next, Math.Max(0f, hwMin), Math.Min(100f, hwMax));

            Output = next;
            return next;
        }
    }
}

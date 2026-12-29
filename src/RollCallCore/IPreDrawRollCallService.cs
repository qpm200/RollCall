using System;

namespace RollCallCore
{
    /// <summary>
    /// Optional extension implemented by services that can stage an unbiased winner draw
    /// at the start of a rolling animation (e.g. to seed a static 24-character clock dial)
    /// without mutating weight history or draw counts until StopRolling() commits it.
    /// Cancelling the roll discards the staged result with zero state pollution.
    /// </summary>
    public interface IPreDrawRollCallService
    {
        /// <summary>
        /// Starts rolling and stages an unbiased candidate winner without mutating live weights.
        /// Returns null if the pool is empty or rolling could not start.
        /// </summary>
        string StartRollingWithStagedWinner();
    }
}

using System;
using System.Collections.Generic;

namespace AMDaemon
{
    public static class Input
    {
        public static InputUnit System { get; } = new InputUnit(false);
        public static LazyCollection<InputUnit> Players { get; } = LazyCollection<InputUnit>.Of(new InputUnit(true), new InputUnit(true));
        internal static void AdvanceFrame()
        {
            System.AdvanceFrame();
            for (int i = 0; i < Players.Count; i++) Players[i].AdvanceFrame();
        }
    }

    public sealed class InputId : IEquatable<InputId>
    {
        public string Value { get; }
        public InputId(string value) => Value = value ?? "";
        public bool Equals(InputId other) => !(other is null) && Value == other.Value;
        public override bool Equals(object obj) => Equals(obj as InputId);
        public override int GetHashCode() => Value.GetHashCode();
        public static bool operator ==(InputId l, InputId r) => object.Equals(l, r);
        public static bool operator !=(InputId l, InputId r) => !object.Equals(l, r);
    }

    internal sealed class SwitchState
    {
        private readonly bool activeLow;
        private bool level, rising, falling;
        internal bool IsOn, HasOnNow, HasOffNow;
        internal SwitchState(bool activeLow) { this.activeLow = activeLow; level = IsOn = activeLow; }
        internal void SetPressed(bool pressed)
        {
            bool next = pressed != activeLow;
            rising |= !level && next;
            falling |= level && !next;
            level = next;
        }
        internal void AdvanceFrame()
        {
            IsOn = level;
            HasOnNow = rising;
            HasOffNow = falling;
            rising = falling = false;
        }
    }

    public struct SwitchInput
    {
        private readonly SwitchState state;
        internal SwitchInput(SwitchState state) => this.state = state;
        public bool IsOn => state?.IsOn ?? false;
        public bool HasOnNow => state?.HasOnNow ?? false;
        public bool HasOffNow => state?.HasOffNow ?? false;
    }
    public sealed class InputUnit
    {
        private readonly Dictionary<string, SwitchState> switches = new Dictionary<string, SwitchState>();
        internal InputUnit(bool player)
        {
            if (player)
                for (int i = 1; i <= 8; i++) switches.Add("button_0" + i, new SwitchState(true));
        }
        private SwitchState State(string name)
        {
            if (!switches.TryGetValue(name, out var state)) switches[name] = state = new SwitchState(false);
            return state;
        }
        public SwitchInput GetSwitch(InputId id) => id == null ? default : new SwitchInput(State(id.Value));
        // Inject physical press/release before Core.Execute. Cached JVS handles see the new frame together.
        public void SetPressed(string name, bool pressed) => State(name).SetPressed(pressed);
        internal void AdvanceFrame()
        {
            foreach (var state in switches.Values) state.AdvanceFrame();
        }
    }
    public static class Output
    {
        public static OutputUnit System { get; } = new OutputUnit();
    }
    public sealed class OutputId : IEquatable<OutputId>
    {
        public string Value { get; }
        public OutputId(string value) => Value = value ?? "";
        public bool Equals(OutputId other) => !(other is null) && Value == other.Value;
        public override bool Equals(object obj) => Equals(obj as OutputId);
        public override int GetHashCode() => Value.GetHashCode();
        public static bool operator ==(OutputId l, OutputId r) => object.Equals(l, r);
        public static bool operator !=(OutputId l, OutputId r) => !object.Equals(l, r);
    }
    public sealed class OutputUnit
    {
        private readonly Dictionary<OutputId, HashSet<int>> switches = new Dictionary<OutputId, HashSet<int>>();
        public SwitchOutput GetSwitch(OutputId id)
        {
            if (id == null) return default;
            if (!switches.TryGetValue(id, out var bits)) switches[id] = bits = new HashSet<int>();
            return new SwitchOutput(bits);
        }
    }
    public struct SwitchOutput
    {
        private readonly HashSet<int> bits;
        internal SwitchOutput(HashSet<int> bits) => this.bits = bits;
        public void Set(int bitIndex, bool on)
        {
            if (on) bits?.Add(bitIndex);
            else bits?.Remove(bitIndex);
        }
        public bool IsSet(int bitIndex) => bits?.Contains(bitIndex) ?? false;
    }
    public static class UsbIO
    {
        public static int NodeCount => Nodes.Count;
        public static LazyCollection<UsbIONode> Nodes { get; } = LazyCollection<UsbIONode>.Of();
    }
    public sealed class UsbIONode { public UsbIOUniqueOutput UniqueOutput { get; } = new UsbIOUniqueOutput(); }
    public sealed class UsbIOUniqueOutput { public bool Set(byte command, byte[] data) => true; }
}

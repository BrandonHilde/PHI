namespace Phi.Compiler.CodeGen.Ir
{
    /// <summary>
    /// The optimiser's steps, each of which can be left out to find which one a wrong program
    /// comes from: PHI_OPT_OFF=share,entry (or all). share: a result made in the register of an
    /// operand read for the last time; entry: registers saved after a method's first test, when
    /// one way returns at once (x64; ARM always does); consts: a test of a number known when
    /// it's built, and a division by a value that's only ever one number; same: what was worked out or read a moment ago used again (its parts: copies,
    /// before, gives); hoist: what a loop works out the same every time, worked out before it;
    /// tidy: ARM's test of a value against 0 as one instruction; rax: x64's value read at once
    /// kept in rax; spare: ARM's x4 and x5 for values no call comes near; limits: ARM's check
    /// of an index against a big number (and a loop's arithmetic and test against one) reading it
    /// from a register, given it once; unroll: ARM's short inner loops done four times a time round
    /// (IrUnroll); tails: x64's loop tests and when dispatches (ARM's dispatches only) written again where
    /// a block jumps to them (IrTails); strides: x64's index arithmetic in a loop kept as a
    /// running total (IrStrides); pointers: there, an element's index stepped as a pointer
    /// once checks as the loop starts show it can't wrap; inline: x64's small methods put in where
    /// they're called (IrInline; ARM's always are); slots: x64's frame slots used again by a value
    /// whose life starts after another's is over; join: x64's blocks in a row made one, after
    /// methods are put in; ranges: index checks left out (x64's and ARM's) where every value the index can
    /// have is inside its limit (IrRanges); bases: x64's address of an array made once in a block;
    /// bytes: x64's byte stored without being narrowed first. PHI_OPT_FN=Heap.Free,Map does
    /// same and hoist only in the methods whose names have one of those in them.
    /// </summary>
    public static class IrOptions
    {
        static readonly HashSet<string> off = (Environment.GetEnvironmentVariable("PHI_OPT_OFF") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();

        /// <summary>
        /// The plainest code PHI writes, for one build: no step of the optimiser, and on x86 every
        /// method the generator's (what PHI_OPT_OFF=all and PHI_IR=0 ask for from outside). phi fuzz
        /// builds each program this way too, so both ways of writing code are checked by one run.
        /// </summary>
        public static bool Plain { get; set; }

        public static bool On(string step) => !Plain && !off.Contains(step) && !off.Contains("all");
    }
}

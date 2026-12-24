using System.Globalization;

namespace Ohno.CircleGame.Gameplay;

// The ranks. N means "no rank" and is never the result of a play.
public enum RankGrade { XH = 0, SH = 1, X = 2, S = 3, A = 4, B = 5, C = 6, D = 7, F = 8, N = 9 }
public interface IRankGradeRecord
{
    ushort N300 { get; }
    ushort N100 { get; }
    ushort N50 { get; }
    ushort NMiss { get; }
    int WholeTotal { get; }
    bool Success { get; }
    int Modifiers { get; }
}
public static class OrdinaryRankGrade
{
    // Divided as float and then compared as double, as stable does.
    public static RankGrade Calculate(IRankGradeRecord record)
    {
        float p300 = (float)record.N300 / (float)record.WholeTotal;
        float p50 = (float)record.N50 / (float)record.WholeTotal; // The total is read a second time here, as in stable.
        if (!record.Success) return RankGrade.F;
        if (p300 == 1f) return Silver(record) ? RankGrade.XH : RankGrade.X;
        if ((double)p300 > .9 && (double)p50 <= .01 && record.NMiss == 0)
            return Silver(record) ? RankGrade.SH : RankGrade.S;
        if (((double)p300 > .8 && record.NMiss == 0) || (double)p300 > .9) return RankGrade.A;
        if (((double)p300 > .7 && record.NMiss == 0) || (double)p300 > .8) return RankGrade.B;
        return (double)p300 > .6 ? RankGrade.C : RankGrade.D;
    }
    private static bool Silver(IRankGradeRecord r) => (r.Modifiers & 8) > 0 || (r.Modifiers & 1024) > 0;
}

namespace Mercurius.Client
{
    // Stock counts and changes as they are written on the screens: "1,204", "+3", "−2.5".
    public static class StockFigures
    {
        public static string Format(decimal quantity) => quantity.ToString("#,0.##");

        public static string Signed(decimal change) => (change > 0 ? "+" : "−") + Format(Math.Abs(change));
    }
}

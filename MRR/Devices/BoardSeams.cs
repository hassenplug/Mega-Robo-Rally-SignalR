namespace MRR.Devices
{
    /// <summary>
    /// What the board says about the floor a robot's camera sees at the end of a phase
    /// (BOARD_AWARE_ALIGNMENT_DESIGN.md, steps 1 and 2): which squares are in front of it, and whether
    /// the seams SeamDetector reads there can show as thin dark lines.
    ///
    /// The camera sees nothing closer than about 48 mm, so it reads the square ahead, not the robot's
    /// own square. Its sideways and heading readings come from the two seams along the sides of the
    /// square ahead. Its forward reading comes from the seam across the far edge of that square, and
    /// also uses the camera height those side seams give.
    ///
    /// A seam shows as a thin dark line only with light floor on both sides. Beside a belt or a pit the
    /// dark print runs up to the seam, and the detector takes the belt edge or a row of dots instead. On
    /// 2026-12-11 (board "All Belts") only 19% of frames were usable, and 3 forward nudge checks
    /// "moved" 22-26 mm when 5-10 mm was asked. A wall on the far seam hides it. Walls elsewhere don't
    /// (2026-12-19, board 16): 42 trusted readings beside walls were blocked, and they were as good as the rest.
    /// </summary>
    public static class BoardSeams
    {
        /// <summary>
        /// Which edges of each tile are light, as drawn (Rotation Up), in the order top, right, bottom,
        /// left; '.' = dark. Taken from the tile art (MRR.Config/wwwroot/images/element{type}_top.png):
        /// an edge is light when under 30% of the pixels in a band 3-12% in from it are dark. The photos
        /// of the printed tiles (images/real) agree. BoardSeamsTests recomputes it from the art.
        ///
        /// Types not listed are treated as dark until checked: the ones with no tile picture (Edge,
        /// CornerEdge, Pusher, Cannon, Wrench, ...), and Block, whose obstacle stands on the square.
        /// </summary>
        public static readonly IReadOnlyDictionary<SquareType, string> LightEdges = new Dictionary<SquareType, string>
        {
            [SquareType.Blank] = "TRBL",
            [SquareType.NormalBelt] = ".R.L",
            [SquareType.NormalTurnCW] = "..BL",
            [SquareType.NormalTurnCCW] = ".RB.",
            [SquareType.NormalMergeLeft] = ".R..",
            [SquareType.NormalMergeRight] = "...L",
            [SquareType.NormalMergeBothSides] = "..B.",
            [SquareType.NormalMergeAll] = "....",
            [SquareType.FastBelt] = ".R.L",
            [SquareType.FastTurnCW] = "..BL",
            [SquareType.FastTurnCCW] = ".RB.",
            [SquareType.FastMergeLeft] = ".R..",
            [SquareType.FastMergeRight] = "...L",
            [SquareType.FastMergeBothSides] = "..B.",
            [SquareType.FastMergeAll] = "....",
            [SquareType.GearCW] = "TRBL",
            [SquareType.GearCCW] = "TRBL",
            [SquareType.Pit] = "....",
            [SquareType.Water] = "TRBL",
            [SquareType.WaterNormalBelt] = ".R.L",
            [SquareType.WaterNormalTurnCW] = "..BL",
            [SquareType.WaterNormalTurnCCW] = ".RB.",
            [SquareType.Flag] = "TRBL",
            [SquareType.StartSquare] = "TRBL",
            [SquareType.RebootToken] = "TRBL",
            [SquareType.Walls] = ".RBL",   // the wall bar is drawn on the top edge
        };

        /// <summary>
        /// One robot's view at the end of a phase. Ahead, AheadLeft, AheadRight and Ahead2 describe
        /// those squares as "{type}:{rotation}" (the numbers stored in BoardItems), or "off" past the
        /// board edge. SideSeams: the two seams along the square ahead can be read (sideways, heading,
        /// and the camera height forward needs). CrossSeam: so can the one across its far edge (forward).
        /// BeltAhead: the square ahead is a belt, so sideways can be read the belt way (SeamDetector,
        /// PhaseCorrection.BeltsEnabled). BeyondLeft/BeyondRight: the left/right seam of the square beyond
        /// (Ahead2) can be read, for the belt reading over that square when a belt's band hides the seams of the
        /// square ahead (PhaseCorrection.FarEnabled).
        /// </summary>
        public record View(int BoardId, int X, int Y, Direction Facing, string Ahead, string AheadLeft,
            string AheadRight, string Ahead2, bool SideSeams, bool CrossSeam, string Reason, bool BeltAhead = false,
            bool BeyondLeft = false, bool BeyondRight = false);

        /// <summary>Conveyor belts of every kind: normal, fast and water; straight, turns and merges.</summary>
        public static bool IsBelt(SquareType type) =>
            type is >= SquareType.NormalBelt and <= SquareType.NormalMergeAll
                 or >= SquareType.FastBelt and <= SquareType.FastMergeAll
                 or >= SquareType.WaterNormalBelt and <= SquareType.WaterNormalTurnCCW;

        private static readonly Direction[] Sides = [Direction.Up, Direction.Right, Direction.Down, Direction.Left];

        /// <summary>The view from <paramref name="position"/>. With no board, or no direction, nothing is ruled out.</summary>
        public static View Look(int boardId, BoardElementCollection? board, RobotLocation position)
        {
            var facing = position.Direction;
            if (board == null || facing == Direction.None)
                return new View(boardId, position.X, position.Y, facing, "", "", "", "", true, true,
                    board == null ? "no board" : "no direction");

            Direction left = Turn(facing, -1), right = Turn(facing, 1);
            var aheadPos = position.CalcNewLocation(1);
            var ahead = board.GetSquare(aheadPos.X, aheadPos.Y);
            var aheadLeft = Neighbor(board, aheadPos, left);
            var aheadRight = Neighbor(board, aheadPos, right);
            var ahead2 = Neighbor(board, aheadPos, facing);

            // A wall on the robot's own front edge doesn't count: it is under the camera, which sees
            // nothing closer than about 48 mm. Nor does a wall on a side seam: the seam still shows beside
            // the wall's foot (2026-12-19). A wall on the far seam stands in front of it, so that one does.
            string? side = ahead == null ? "facing the board edge"
                : Blocker("left seam", ahead, left, aheadLeft, wallHides: false)
                  ?? Blocker("right seam", ahead, right, aheadRight, wallHides: false);
            string? cross = side == null && ahead != null ? Blocker("far seam", ahead, facing, ahead2, wallHides: true) : null;

            string reason = side != null ? $"side seams unreadable ({side})"
                : cross != null ? $"far seam unreadable ({cross})"
                : "seams readable";
            // The column seams carry on into the square beyond; as for the square ahead, past the board edge beside
            // it counts as light.
            bool beyondLeft = false, beyondRight = false;
            if (ahead2 != null)
            {
                var beyondPos = aheadPos.CalcNewLocation(1);
                beyondLeft = Blocker("beyond left seam", ahead2, left, Neighbor(board, beyondPos, left), wallHides: false) == null;
                beyondRight = Blocker("beyond right seam", ahead2, right, Neighbor(board, beyondPos, right), wallHides: false) == null;
            }
            return new View(boardId, position.X, position.Y, facing, Describe(ahead), Describe(aheadLeft),
                Describe(aheadRight), Describe(ahead2), side == null, side == null && cross == null, reason,
                ahead != null && IsBelt(ahead.Type), beyondLeft, beyondRight);
        }

        /// <summary>True if the edge of <paramref name="square"/> facing <paramref name="side"/> is light.</summary>
        public static bool IsLight(BoardElement square, Direction side)
        {
            if (!LightEdges.TryGetValue(square.Type, out var edges)) return false;
            // The art turns clockwise one step per Rotation after Up (None = Up), as in the editor's
            // rotationToDeg; so the art edge now facing `side` is `side` turned back by that much.
            int steps = square.Rotation == Direction.None ? 0 : (int)square.Rotation - 1;
            return edges[((int)side - 1 - steps + 8) % 4] != '.';
        }

        /// <summary>The walls of a square, as the sides they stand on.</summary>
        public static IEnumerable<Direction> WallSides(BoardElement square) =>
            Sides.Where(s => square.HasWall(Opposite(s)));

        // Why the seam on `side` of `a` (between it and `b`, null = past the board edge) can't be read,
        // or null if it can. Past the board edge counts as light: there is only the border and the rail.
        // wallHides: whether a wall standing on this seam hides it. Where it doesn't, the dark wall bar a
        // Walls tile's art draws on that edge doesn't count either: on the board the wall is that bar.
        private static string? Blocker(string name, BoardElement a, Direction side, BoardElement? b, bool wallHides)
        {
            bool wall = WallBetween(a, side, b);
            if (wall && wallHides) return $"{name}: wall";
            if (!IsLight(a, side) && !(wall && a.Type == SquareType.Walls)) return $"{name}: {a.Type} ahead";
            if (b != null && !IsLight(b, Opposite(side)) && !(wall && b.Type == SquareType.Walls))
                return $"{name}: {b.Type} beside it";
            return null;
        }

        // A wall on the edge between `a` and its neighbor `b` on `side` (either may be null). HasWall(d)
        // is a wall on the square's edge opposite d, as in FlagDistances.
        private static bool WallBetween(BoardElement? a, Direction side, BoardElement? b) =>
            a?.HasWall(Opposite(side)) == true || b?.HasWall(side) == true;

        private static BoardElement? Neighbor(BoardElementCollection board, RobotLocation from, Direction way)
        {
            var (dx, dy) = RotationFunctions.MovementOffset(way);
            return board.GetSquare(from.X + dx, from.Y + dy);
        }

        private static Direction Turn(Direction d, int quarterTurnsClockwise) =>
            (Direction)(((int)d - 1 + quarterTurnsClockwise + 8) % 4 + 1);

        private static Direction Opposite(Direction d) => Turn(d, 2);

        private static string Describe(BoardElement? square) =>
            square == null ? "off" : $"{(int)square.Type}:{(int)square.Rotation}";
    }
}

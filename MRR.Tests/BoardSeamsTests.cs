using System.Text.RegularExpressions;
using MRR.Devices;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MRR.Tests;

/// <summary>
/// BoardSeams: which seams in front of a robot the board says can be read, and its table of light
/// tile edges, which must match the tile art.
/// </summary>
public class BoardSeamsTests
{
    // A 5x5 board of plain squares; the robot stands at (2,3) facing Up, so the square ahead is (2,2),
    // ahead-left (1,2), ahead-right (3,2) and two ahead (2,1). Up is toward row 0.
    private static BoardElementCollection PlainBoard()
    {
        var board = new BoardElementCollection(5, 5);
        for (int x = 0; x < 5; x++)
            for (int y = 0; y < 5; y++)
                board.SetSquare(x, y, SquareType.Blank, Direction.None, new BoardActionsCollection());
        return board;
    }

    private static BoardElement Set(BoardElementCollection board, int x, int y, SquareType type, Direction rotation) =>
        board.SetSquare(x, y, type, rotation, new BoardActionsCollection());

    private static BoardSeams.View LookUp(BoardElementCollection board, int x = 2, int y = 3) =>
        BoardSeams.Look(7, board, new RobotLocation(Direction.Up, x, y));

    [Fact]
    public void PlainTiles_AllSeamsReadable()
    {
        var view = LookUp(PlainBoard());
        Assert.True(view.SideSeams);
        Assert.True(view.CrossSeam);
        Assert.Equal("seams readable", view.Reason);
        Assert.Equal((7, 2, 3, Direction.Up), (view.BoardId, view.X, view.Y, view.Facing));
        Assert.Equal("0:0", view.Ahead);
    }

    [Fact]
    public void BeltAcrossAhead_BeyondSidesReadable()
    {
        var board = PlainBoard();
        Set(board, 2, 2, SquareType.NormalBelt, Direction.Right);  // a belt across the view
        var view = LookUp(board);
        Assert.True(view.BeltAhead);
        Assert.True(view.BeyondLeft);                               // the square beyond (2,1) is plain
        Assert.True(view.BeyondRight);
    }

    [Fact]
    public void BeyondSide_BesideAPit_IsNotReadable()
    {
        var board = PlainBoard();
        Set(board, 2, 2, SquareType.NormalBelt, Direction.Right);
        Set(board, 1, 1, SquareType.Pit, Direction.None);           // beside the square beyond, on the left
        var view = LookUp(board);
        Assert.False(view.BeyondLeft);
        Assert.True(view.BeyondRight);
    }

    [Fact]
    public void NoSquareBeyond_NeitherSideReadable()
    {
        var view = LookUp(PlainBoard(), y: 1);                      // ahead is row 0, beyond is off the board
        Assert.False(view.BeyondLeft);
        Assert.False(view.BeyondRight);
    }

    [Fact]
    public void BeltAheadRunningAway_SidesReadable_FarSeamNot()
    {
        var board = PlainBoard();
        Set(board, 2, 2, SquareType.NormalBelt, Direction.Up);   // belt along the robot's column
        var view = LookUp(board);
        Assert.True(view.SideSeams);                             // a belt's sides are light
        Assert.False(view.CrossSeam);                            // its ends are dark
        Assert.Equal("far seam unreadable (far seam: NormalBelt ahead)", view.Reason);
        Assert.Equal("10:1", view.Ahead);
    }

    [Theory]
    [InlineData(SquareType.NormalBelt, true)]
    [InlineData(SquareType.FastMergeAll, true)]
    [InlineData(SquareType.WaterNormalTurnCCW, true)]
    [InlineData(SquareType.Water, false)]
    [InlineData(SquareType.GearCW, false)]
    [InlineData(SquareType.Blank, false)]
    public void BeltAhead_IsAnyKindOfBeltInTheSquareAhead(SquareType type, bool belt)
    {
        var board = PlainBoard();
        Set(board, 2, 2, type, Direction.Right);
        Assert.Equal(belt, LookUp(board).BeltAhead);
        Set(board, 2, 2, SquareType.Blank, Direction.None);
        Set(board, 3, 2, type, Direction.Right);                  // beside the square ahead doesn't count
        Assert.False(LookUp(board).BeltAhead);
    }

    [Fact]
    public void BeltBesideRunningAcross_SideSeamUnreadable()
    {
        var board = PlainBoard();
        Set(board, 3, 2, SquareType.NormalBelt, Direction.Right);   // its dark end faces the square ahead
        var view = LookUp(board);
        Assert.False(view.SideSeams);
        Assert.False(view.CrossSeam);
        Assert.Equal("side seams unreadable (right seam: NormalBelt beside it)", view.Reason);
    }

    [Fact]
    public void BeltBesideRunningAlong_SideSeamReadable()
    {
        var board = PlainBoard();
        Set(board, 3, 2, SquareType.FastBelt, Direction.Down);   // its light side faces the square ahead
        Assert.True(LookUp(board).CrossSeam);
    }

    [Fact]
    public void Rotation_TurnsTheArtClockwise()
    {
        // NormalTurnCW as drawn: top and right dark, bottom and left light. Turned 180 degrees (Down),
        // the dark edges face down and left.
        var square = new BoardElement(0, 0, SquareType.NormalTurnCW, Direction.Down);
        Assert.True(BoardSeams.IsLight(square, Direction.Up));
        Assert.True(BoardSeams.IsLight(square, Direction.Right));
        Assert.False(BoardSeams.IsLight(square, Direction.Down));
        Assert.False(BoardSeams.IsLight(square, Direction.Left));
        // Turned once (Right): top dark edge now faces right, right dark edge faces down.
        var right = new BoardElement(0, 0, SquareType.NormalTurnCW, Direction.Right);
        Assert.Equal([true, false, false, true],
            new[] { Direction.Up, Direction.Right, Direction.Down, Direction.Left }.Select(d => BoardSeams.IsLight(right, d)));
    }

    [Fact]
    public void PitAhead_NothingReadable()
    {
        var board = PlainBoard();
        Set(board, 2, 2, SquareType.Pit, Direction.None);
        var view = LookUp(board);
        Assert.False(view.SideSeams);
        Assert.Equal("side seams unreadable (left seam: Pit ahead)", view.Reason);
    }

    [Fact]
    public void WallOnTheFarEdge_EitherSquareHoldingIt_FarSeamUnreadable()
    {
        // A wall on the top edge of the square ahead, stored on that square...
        var board = PlainBoard();
        board.GetSquare(2, 2)!.AddWall(Direction.Down);          // HasWall(Down) = a wall on its top edge
        Assert.Equal("far seam unreadable (far seam: wall)", LookUp(board).Reason);
        // ...or on the bottom edge of the square beyond it.
        board = PlainBoard();
        board.GetSquare(2, 1)!.AddWall(Direction.Up);
        Assert.Equal("far seam unreadable (far seam: wall)", LookUp(board).Reason);
    }

    [Fact]
    public void WallRightInFront_UnderTheCamera_AllReadable()
    {
        var board = PlainBoard();
        board.GetSquare(2, 3)!.AddWall(Direction.Down);          // the robot's own top edge
        Assert.Equal("seams readable", LookUp(board).Reason);
        board = PlainBoard();
        board.GetSquare(2, 2)!.AddWall(Direction.Up);            // the same edge, stored on the square ahead
        Assert.Equal("seams readable", LookUp(board).Reason);
    }

    [Fact]
    public void WallOnASideSeam_EitherSquareHoldingIt_Readable()
    {
        var board = PlainBoard();
        board.GetSquare(2, 2)!.AddWall(Direction.Right);         // HasWall(Right) = a wall on its left edge
        Assert.Equal("seams readable", LookUp(board).Reason);
        board = PlainBoard();
        board.GetSquare(3, 2)!.AddWall(Direction.Right);         // the right seam, from the square beside it
        Assert.Equal("seams readable", LookUp(board).Reason);
    }

    [Fact]
    public void WallsTileBeside_ItsBarOnTheSeam_Readable()
    {
        // The Walls art draws a dark bar on its top edge; turned Right, that is its right edge: the left
        // seam of the square ahead. On the board the bar is the wall, and the seam shows beside it.
        var board = PlainBoard();
        Set(board, 1, 2, SquareType.Walls, Direction.Right);
        board.GetSquare(1, 2)!.AddWall(Direction.None);          // Parameter 0: the wall follows the Rotation
        Assert.True(board.GetSquare(1, 2)!.HasWall(Direction.Left));
        Assert.Equal("seams readable", LookUp(board).Reason);
    }

    [Fact]
    public void WallsTileBeside_NoWallOnTheSeam_StillDarkEdge()
    {
        // The same tile with no wall action: the art's dark edge still counts, as for any other tile.
        var board = PlainBoard();
        Set(board, 1, 2, SquareType.Walls, Direction.Right);
        Assert.Equal("side seams unreadable (left seam: Walls beside it)", LookUp(board).Reason);
    }

    [Fact]
    public void FacingTheBoardEdge_NothingReadable()
    {
        var view = LookUp(PlainBoard(), y: 0);
        Assert.False(view.SideSeams);
        Assert.Equal("side seams unreadable (facing the board edge)", view.Reason);
        Assert.Equal("off", view.Ahead);
    }

    [Fact]
    public void EdgeColumn_PastTheBoardEdgeCountsAsLight()
    {
        var view = LookUp(PlainBoard(), x: 0);
        Assert.Equal("off", view.AheadLeft);
        Assert.True(view.CrossSeam);
    }

    [Fact]
    public void TileWithNoPicture_CountsAsDark()
    {
        var board = PlainBoard();
        Set(board, 1, 2, SquareType.Pusher, Direction.Up);
        Assert.Equal("side seams unreadable (left seam: Pusher beside it)", LookUp(board).Reason);
    }

    [Fact]
    public void NoBoard_NothingRuledOut()
    {
        var view = BoardSeams.Look(0, null, new RobotLocation(Direction.Up, 2, 3));
        Assert.True(view.SideSeams && view.CrossSeam);
        Assert.Equal("no board", view.Reason);
    }

    // An edge of the art is light when under 30% of the pixels in a band 3-12% in from it (over the
    // middle 70% of its length) are darker than 90 (luma). The same measure as BoardSeams.LightEdges' comment.
    private static string EdgesFromArt(string path)
    {
        using var image = Image.Load<Rgb24>(path);
        int w = image.Width, h = image.Height, a = (int)(0.03 * w), b = (int)(0.12 * w), lo = (int)(0.15 * w), hi = (int)(0.85 * w);
        bool Light(Func<int, int, (int X, int Y)> at)
        {
            int dark = 0, n = 0;
            for (int i = a; i < b; i++)
                for (int j = lo; j < hi; j++)
                {
                    var (x, y) = at(i, j);
                    var p = image[x, y];
                    if (0.299 * p.R + 0.587 * p.G + 0.114 * p.B < 90) dark++;
                    n++;
                }
            return dark < 0.3 * n;
        }
        return string.Concat(
            Light((i, j) => (j, i)) ? "T" : ".",
            Light((i, j) => (w - 1 - i, j)) ? "R" : ".",
            Light((i, j) => (j, h - 1 - i)) ? "B" : ".",
            Light((i, j) => (i, j)) ? "L" : ".");
    }

    [Fact]
    public void LightEdges_MatchTheTileArt()
    {
        var dir = FindImages();
        var seen = new HashSet<SquareType>();
        foreach (var path in Directory.GetFiles(dir, "element*_top.png"))
        {
            var type = (SquareType)int.Parse(Regex.Match(Path.GetFileName(path), @"^element(\d+)").Groups[1].Value);
            if (!BoardSeams.LightEdges.TryGetValue(type, out var expected)) continue;
            var fromArt = EdgesFromArt(path);
            Assert.True(expected == fromArt, $"{Path.GetFileName(path)}: table {expected}, art {fromArt}");
            seen.Add(type);
        }
        // Every type in the table has a picture to check it against.
        Assert.Empty(BoardSeams.LightEdges.Keys.Except(seen));
    }

    private static string FindImages()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "MRR.Config", "wwwroot", "images");
            if (File.Exists(Path.Combine(candidate, "element0_top.png"))) return candidate;
        }
        throw new DirectoryNotFoundException("MRR.Config/wwwroot/images not found above the test output directory.");
    }
}

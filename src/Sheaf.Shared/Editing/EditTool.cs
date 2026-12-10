namespace Sheaf.Shared.Editing;

/// <summary>What a pointer on the page does.</summary>
public enum EditTool
{
    Select, Hand,
    Text, Rectangle, Ellipse, Line, Arrow, Draw, Image,
    Highlight, Underline, Strikeout, Note,
    Signature, Date, Check, Cross,
    RedactRectangle, RedactEllipse, RedactFreeform, RedactText,
    Triangle, SemiCircle, Pie, Curve, SelectText, LiftRectangle, LiftFreeform,
    Heart, Star, Parallelogram,
    EraseArea, EraseStroke, LiftPen, VertexSelect, PenPath, Zoom, Lasso,
}

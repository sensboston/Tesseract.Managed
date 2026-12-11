namespace Tesseract.CCStruct;

// Quadratic coefficients from ccstruct/quadratc.h.
internal struct QUAD_COEFFS
{
    internal double a;
    internal float b;
    internal float c;

    // QUAD_COEFFS::QUAD_COEFFS, quadratc.h.
    internal QUAD_COEFFS(double xsq, float x, float constant)
    {
        a = xsq;
        b = x;
        c = constant;
    }

    // QUAD_COEFFS::y, quadratc.h.
    internal readonly float y(float x) => (float)((a * x + b) * x + c);

    // QUAD_COEFFS::move, quadratc.h.
    internal void move(ICOORD vec)
    {
        short p = vec.x();
        short q = vec.y();
        c = (float)(c - b * p + a * p * p + q);
        b = (float)(b - 2 * a * p);
    }
}

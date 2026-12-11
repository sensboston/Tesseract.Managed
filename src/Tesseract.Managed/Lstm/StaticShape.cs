// Port of Tesseract 5.5.5 src/lstm/static_shape.h.
// Print and Serialize are diagnostic/model-writing paths and are not ported.
using Tesseract.CCUtil;

namespace Tesseract.Lstm;

internal enum LossType
{
    LT_NONE,
    LT_CTC,
    LT_SOFTMAX,
    LT_LOGISTIC,
}

internal sealed class StaticShape
{
    internal int batch;
    internal int height;
    internal int width;
    internal int depth;
    internal LossType loss_type;

    // static_shape.h: StaticShape(): all members zero, loss_type LT_NONE.
    internal StaticShape()
    {
    }

    // static_shape.h: the implicit copy constructor. Upstream passes and returns shapes by
    // value; the port copies explicitly where upstream copies.
    internal StaticShape(StaticShape other)
    {
        batch = other.batch;
        height = other.height;
        width = other.width;
        depth = other.depth;
        loss_type = other.loss_type;
    }

    // static_shape.h: StaticShape::SetShape.
    internal void SetShape(int batch, int height, int width, int depth)
    {
        this.batch = batch;
        this.height = height;
        this.width = width;
        this.depth = depth;
    }

    // static_shape.h: StaticShape::DeSerialize.
    internal bool DeSerialize(TFile fp)
    {
        int tmp = 0;
        bool result = fp.DeSerialize(out batch) && fp.DeSerialize(out height) &&
            fp.DeSerialize(out width) && fp.DeSerialize(out depth) && fp.DeSerialize(out tmp);
        loss_type = (LossType)tmp;
        return result;
    }
}

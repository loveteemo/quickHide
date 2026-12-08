using System.Drawing;
using System.Windows.Forms;

namespace quickHide
{
    // 保留原生数值校验和键盘操作，由外部主题按钮提供加减操作。
    class FlatNumericUpDown : NumericUpDown
    {
        bool arranging;

        public FlatNumericUpDown()
        {
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Panel;
            ForeColor = Theme.Fg;
            TextAlign = HorizontalAlignment.Right;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            base.OnPaint(e);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging) return;
            arranging = true;
            try
            {
                base.OnLayout(e);
                foreach (Control child in Controls)
                {
                    var edit = child as TextBox;
                    if (edit == null) child.Visible = false;
                    else
                    {
                        edit.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
                        edit.AccessibleName = AccessibleName;
                    }
                }
            }
            finally { arranging = false; }
        }
    }
}

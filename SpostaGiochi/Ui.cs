using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SpostaGiochi
{
    /// <summary>Colori e piccoli mattoni dell'interfaccia, con lo stesso stile dell'anteprima.</summary>
    static class Ui
    {
        // Colori del tema attivo: cambiano con ApplyTheme (chiaro / scuro, come nell'anteprima).
        public static Brush Accent, OnAccent, AccentSoft, Bg, Surface, Side, Line, Ink, Muted,
            Ok, OkSoft, Warn, WarnSoft, WarnLine, Bad, BadSoft, BadLine;
        public static bool IsDark { get; private set; }

        static Ui() { ApplyTheme(false); }

        public static void ApplyTheme(bool dark)
        {
            IsDark = dark;
            Brush P(string light, string darkHex) => Hex(dark ? darkHex : light);
            Accent = P("#2346e0", "#7d97ff");
            OnAccent = P("#ffffff", "#0d1a4f");
            AccentSoft = P("#e8edfd", "#26305a");
            Bg = P("#f4f5f8", "#1b1d24");
            Surface = P("#ffffff", "#24262e");
            Side = P("#eceef3", "#1f2128");
            Line = P("#dfe2ea", "#363944");
            Ink = P("#1b1e27", "#eceef4");
            Muted = P("#5f6577", "#a3a9b8");
            Ok = P("#1d7a46", "#6fd39b");
            OkSoft = P("#e3f4ea", "#1d3327");
            Warn = P("#8a5a00", "#ffbf5c");
            WarnSoft = P("#fff4d9", "#3a2e18");
            WarnLine = P("#f0d58a", "#6b5426");
            Bad = P("#b3261e", "#ff8a7d");
            BadSoft = P("#fde8e6", "#3d2220");
            BadLine = P("#f2b8b5", "#6e3530");

            // Stili per caselle di testo, menu a tendina, caselle di spunta e barre di scorrimento.
            var res = Application.Current?.Resources;
            if (res == null) return;
            foreach (var kv in new (string, Brush)[] { ("Bg", Bg), ("Surface", Surface), ("Side", Side), ("Line", Line), ("Ink", Ink), ("Muted", Muted), ("Accent", Accent), ("AccentSoft", AccentSoft), ("OnAccent", OnAccent) })
                res[kv.Item1] = kv.Item2;
            if (!stylesLoaded)
            {
                res.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Parse(Styles));
                stylesLoaded = true;
            }
        }

        static bool stylesLoaded;

        const string Styles = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style TargetType='TextBox'>
    <Setter Property='Background' Value='{DynamicResource Surface}'/>
    <Setter Property='Foreground' Value='{DynamicResource Ink}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource Ink}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource Accent}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Line}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Ink}'/>
    <Setter Property='Padding' Value='10,6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='b' Background='Transparent' CornerRadius='6' Padding='{TemplateBinding Padding}'>
            <ContentPresenter/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource AccentSoft}'/></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter Property='Foreground' Value='{DynamicResource Accent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource Ink}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='ToggleButton'>
                  <Border x:Name='b' Background='{DynamicResource Surface}' BorderBrush='{DynamicResource Line}' BorderThickness='1' CornerRadius='8'>
                    <Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,10,0' Data='M0,0 L4,4 L8,0' Stroke='{DynamicResource Muted}' StrokeThickness='1.6'/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible='False' Margin='10,6,28,6' VerticalAlignment='Center'
                              Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'/>
            <Popup IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>
              <Border Background='{DynamicResource Surface}' BorderBrush='{DynamicResource Line}' BorderThickness='1' CornerRadius='8' Padding='4' Margin='0,4,0,0'
                      MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'>
                <ScrollViewer MaxHeight='320'><ItemsPresenter/></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{DynamicResource Ink}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <StackPanel Orientation='Horizontal' Background='Transparent'>
            <Border x:Name='box' Width='18' Height='18' CornerRadius='5' BorderThickness='1.5' BorderBrush='{DynamicResource Muted}' Background='{DynamicResource Surface}'>
              <Path x:Name='tick' Data='M3.5,9 L7.5,13 L14.5,5' Stroke='{DynamicResource OnAccent}' StrokeThickness='2.2' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Visibility='Collapsed'/>
            </Border>
            <ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center'/>
          </StackPanel>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='box' Property='Background' Value='{DynamicResource Accent}'/>
              <Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource Accent}'/>
              <Setter TargetName='tick' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='10'/>
    <Setter Property='MinWidth' Value='10'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Track x:Name='PART_Track' IsDirectionReversed='True'>
            <Track.Thumb>
              <Thumb>
                <Thumb.Template>
                  <ControlTemplate TargetType='Thumb'>
                    <Border Background='{DynamicResource Line}' CornerRadius='4' Margin='2,0'/>
                  </ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
          </Track>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

        /// <summary>Vero se in Windows è scelto il tema scuro per le app.</summary>
        public static bool WindowsIsDark()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Barra del titolo scura o chiara (Windows 10 1809+ e Windows 11).</summary>
        public static void TitleBar(Window w, bool dark)
        {
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int v = dark ? 1 : 0;
            if (DwmSetWindowAttribute(h, 20, ref v, 4) != 0) DwmSetWindowAttribute(h, 19, ref v, 4);
        }

        public static Brush Hex(string h)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h);
            b.Freeze();
            return b;
        }

        public static TextBlock T(string text, double size = 14, bool bold = false, Brush fg = null, bool wrap = true)
        {
            return new TextBlock
            {
                Text = text, FontSize = size, Foreground = fg ?? Ink,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            };
        }

        public static Button B(string text, Action click, bool primary = false, bool danger = false)
        {
            var b = new Button
            {
                Content = text, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0),
                FontSize = 13.5, Cursor = System.Windows.Input.Cursors.Hand,
                Background = primary ? Accent : danger ? BadSoft : Surface,
                Foreground = primary ? OnAccent : danger ? Bad : Ink,
                BorderBrush = primary ? Accent : Line, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            b.Template = RoundTemplate();
            b.Click += (s, e) => click();
            return b;
        }

        static ControlTemplate roundTemplate;
        static ControlTemplate RoundTemplate()
        {
            if (roundTemplate != null) return roundTemplate;
            var t = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            t.VisualTree = bd;
            var dis = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            dis.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
            t.Triggers.Add(dis);
            var hov = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hov.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88));
            t.Triggers.Add(hov);
            roundTemplate = t;
            return t;
        }

        public static Border Card(UIElement child, Brush bg = null, Brush border = null, double pad = 16)
        {
            return new Border
            {
                Child = child, Background = bg ?? Surface, BorderBrush = border ?? Line,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(pad), Margin = new Thickness(0, 0, 0, 12),
            };
        }

        public static Border Pill(string text, Brush fg, Brush bg)
        {
            return new Border
            {
                Child = T(text, 12, true, fg, false), Background = bg, CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        public static StackPanel Row(params UIElement[] items)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var i in items) p.Children.Add(i);
            return p;
        }

        public static StackPanel Col(params UIElement[] items)
        {
            var p = new StackPanel();
            foreach (var i in items) p.Children.Add(i);
            return p;
        }

        public static T M<T>(this T e, double l, double t, double r, double b) where T : FrameworkElement
        {
            e.Margin = new Thickness(l, t, r, b);
            return e;
        }

        /// <summary>Riquadro di avviso con titolo e motivazioni.</summary>
        public static Border Notice(string title, string body, bool bad)
        {
            return Card(Col(T(title, 14, true, bad ? Bad : Warn), T(body, 13, false, Ink).M(0, 4, 0, 0)),
                bad ? BadSoft : WarnSoft, bad ? BadLine : WarnLine, 12);
        }

        public static ProgressBar Bar(double value)
        {
            return new ProgressBar
            {
                Minimum = 0, Maximum = 1, Value = value, Height = 8, Foreground = Accent,
                Background = Side, BorderThickness = new Thickness(0), Margin = new Thickness(0, 8, 0, 4),
            };
        }
    }

    static class UiExt
    {
        public static FrameworkElement Centered(this FrameworkElement e)
        {
            e.HorizontalAlignment = HorizontalAlignment.Center;
            e.VerticalAlignment = VerticalAlignment.Center;
            return e;
        }
    }
}

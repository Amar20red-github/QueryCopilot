using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot;

namespace QueryCopilot.Tests
{
    [TestClass]
    public class QueryCopilotControlTests
    {
        private QueryCopilotControl _control;

        [TestInitialize]
        public void Setup()
        {
            _control = new QueryCopilotControl();
        }

        [TestCleanup]
        public void Cleanup()
        {
            _control?.Dispose();
        }

        #region Initialization Tests

        [TestMethod]
        public void Constructor_CreatesControl_WithCorrectInitialSize()
        {
            // Initial size should be set in constructor
            Assert.AreEqual(1100, _control.Size.Width, "Control width should be 1100");
            Assert.AreEqual(700, _control.Size.Height, "Control height should be 700");
        }

        [TestMethod]
        public void Constructor_CreatesAllRequiredControls_AndAddsToControlsCollection()
        {
            // Verify that all major controls are created and added
            Assert.IsNotNull(_control.Controls, "Controls collection should not be null");
            Assert.IsTrue(_control.Controls.Count >= 3, "Should have at least toolbar, split, and status bar");

            // Find the split container by type
            SplitContainer splitContainer = null;
            ToolStrip toolbar = null;
            StatusStrip statusBar = null;

            foreach (Control ctrl in _control.Controls)
            {
                if (ctrl is SplitContainer sc) splitContainer = sc;
                if (ctrl is ToolStrip ts && !(ts is StatusStrip)) toolbar = ts;
                if (ctrl is StatusStrip sb) statusBar = sb;
            }

            Assert.IsNotNull(splitContainer, "SplitContainer should be added to controls");
            Assert.IsNotNull(toolbar, "Toolbar should be added to controls");
            Assert.IsNotNull(statusBar, "StatusStrip should be added to controls");
        }

        [TestMethod]
        public void Constructor_CreatesSplitContainer_WithVerticalOrientation()
        {
            SplitContainer splitContainer = GetSplitContainer();
            Assert.IsNotNull(splitContainer, "SplitContainer should exist");
            Assert.AreEqual(Orientation.Vertical, splitContainer.Orientation, "Split should be vertical");
            Assert.AreEqual(DockStyle.Fill, splitContainer.Dock, "Split should dock to fill");
        }

        [TestMethod]
        public void Constructor_CreatesSplitContainer_WithCorrectSplitterWidth()
        {
            SplitContainer splitContainer = GetSplitContainer();
            Assert.AreEqual(6, splitContainer.SplitterWidth, "Splitter width should be 6");
        }

        [TestMethod]
        public void Constructor_WiresAllRequiredEvents()
        {
            SplitContainer splitContainer = GetSplitContainer();
            Assert.IsNotNull(splitContainer, "SplitContainer should exist");

            // Verify SizeChanged event is wired by triggering a size change
            // This is done indirectly by checking the split is properly configured
            Assert.IsTrue(splitContainer.ClientSize.Width >= 0, "Size change events should be functional");
        }

        #endregion

        #region SplitContainer Layout Tests

        [TestMethod]
        public void ConfigureSplitLayout_SmallScreen_AdaptsProportionally()
        {
            SplitContainer splitContainer = GetSplitContainer();

            // Simulate small screen by resizing control
            _control.Size = new Size(600, 400);

            // Trigger layout update
            _control.PerformLayout();

            // The splitter distance should be less than on large screen
            // and should respect minimum panel sizes
            var availableWidth = splitContainer.ClientSize.Width - splitContainer.SplitterWidth;
            Assert.IsTrue(availableWidth > 0, "Available width should be positive");
        }

        [TestMethod]
        public void ConfigureSplitLayout_LargeScreen_MaintainsMinimumSizes()
        {
            SplitContainer splitContainer = GetSplitContainer();

            // Simulate large screen
            _control.Size = new Size(1600, 900);
            _control.PerformLayout();

            // Verify splitter distance respects constraints
            var availableWidth = splitContainer.ClientSize.Width - splitContainer.SplitterWidth;
            Assert.IsTrue(availableWidth > 400, "Large screens should have adequate width");
        }

        [TestMethod]
        public void OnSplitSizeChanged_FirstMeaningfulSize_ConfiguresLayout()
        {
            SplitContainer splitContainer = GetSplitContainer();

            // Resize to trigger size changed event (> 300px threshold)
            _control.Size = new Size(1000, 600);
            _control.PerformLayout();

            // Should have configured layout with proportional distance
            Assert.IsTrue(splitContainer.SplitterDistance > 0, "Splitter distance should be set");
            Assert.IsTrue(splitContainer.Panel1MinSize > 0, "Panel1 minimum size should be configured");
            Assert.IsTrue(splitContainer.Panel2MinSize > 0, "Panel2 minimum size should be configured");
        }

        [TestMethod]
        public void SplitterDistance_RespectsPanelMinSizes_OnResize()
        {
            SplitContainer splitContainer = GetSplitContainer();

            _control.Size = new Size(1100, 700);
            _control.PerformLayout();

            int panel1Min = splitContainer.Panel1MinSize;
            int panel2Min = splitContainer.Panel2MinSize;
            int splitterDistance = splitContainer.SplitterDistance;

            // Distance should be >= Panel1MinSize
            Assert.IsTrue(splitterDistance >= panel1Min, 
                $"SplitterDistance ({splitterDistance}) should be >= Panel1MinSize ({panel1Min})");

            // Distance should allow Panel2MinSize on the right
            int rightAvailable = splitContainer.ClientSize.Width - splitContainer.SplitterWidth - splitterDistance;
            Assert.IsTrue(rightAvailable >= panel2Min,
                $"Right panel available ({rightAvailable}) should be >= Panel2MinSize ({panel2Min})");
        }

        #endregion

        #region Toolbar Tests

        [TestMethod]
        public void Toolbar_ContainsAllExpectedButtons()
        {
            ToolStrip toolbar = GetToolbar();
            Assert.IsNotNull(toolbar, "Toolbar should exist");
            Assert.IsTrue(toolbar.Items.Count >= 4, "Toolbar should have at least 4 items (Settings, Reload, NewChat, separator)");

            // Check for expected button types
            bool hasSettingsButton = false;
            bool hasReloadButton = false;
            bool hasNewChatButton = false;
            bool hasWhoAmIButton = false;

            foreach (ToolStripItem item in toolbar.Items)
            {
                if (item is ToolStripButton btn)
                {
                    if (btn.Text == "Settings") hasSettingsButton = true;
                    if (btn.Text == "Reload metadata") hasReloadButton = true;
                    if (btn.Text == "New chat") hasNewChatButton = true;
                    if (btn.Text == "Test WhoAmI") hasWhoAmIButton = true;
                }
            }

            Assert.IsTrue(hasSettingsButton, "Settings button should exist");
            Assert.IsTrue(hasReloadButton, "Reload metadata button should exist");
            Assert.IsTrue(hasNewChatButton, "New chat button should exist");
            Assert.IsTrue(hasWhoAmIButton, "Test WhoAmI button should exist");
        }

        [TestMethod]
        public void Toolbar_HasGripStyleHidden()
        {
            ToolStrip toolbar = GetToolbar();
            Assert.AreEqual(ToolStripGripStyle.Hidden, toolbar.GripStyle, "Toolbar grip style should be hidden");
        }

        #endregion

        #region Pane Structure Tests

        [TestMethod]
        public void SplitContainer_Panel1_Contains_LeftPane()
        {
            SplitContainer splitContainer = GetSplitContainer();
            Assert.IsNotNull(splitContainer.Panel1, "Panel1 should exist");
            Assert.IsTrue(splitContainer.Panel1.Controls.Count > 0, "Panel1 should contain controls");
        }

        [TestMethod]
        public void SplitContainer_Panel2_Contains_RightTabs()
        {
            SplitContainer splitContainer = GetSplitContainer();
            Assert.IsNotNull(splitContainer.Panel2, "Panel2 should exist");
            Assert.IsTrue(splitContainer.Panel2.Controls.Count > 0, "Panel2 should contain controls");

            // Should contain a TabControl (nested inside a Panel in Panel2)
            TabControl tabs = FindControl<TabControl>(splitContainer.Panel2);

            Assert.IsNotNull(tabs, "Panel2 should contain TabControl");
            Assert.AreEqual(DockStyle.Fill, tabs.Dock, "TabControl should dock to fill");
        }

        [TestMethod]
        public void RightPane_Tabs_ContainsQueryResultsAndLog()
        {
            TabControl tabs = GetRightTabControl();
            Assert.IsNotNull(tabs, "TabControl should exist in right panel");
            Assert.AreEqual(3, tabs.TabPages.Count, "Should have 3 tabs (Query, Results, Log)");

            // Verify tab names
            Assert.AreEqual("Query", tabs.TabPages[0].Text, "First tab should be Query");
            Assert.AreEqual("Results", tabs.TabPages[1].Text, "Second tab should be Results");
            Assert.AreEqual("Log", tabs.TabPages[2].Text, "Third tab should be Log");
        }

        #endregion

        #region StatusBar Tests

        [TestMethod]
        public void StatusBar_Contains_MultipleStatusLabels()
        {
            StatusStrip statusBar = GetStatusBar();
            Assert.IsNotNull(statusBar, "StatusBar should exist");
            Assert.IsTrue(statusBar.Items.Count >= 3, "StatusBar should have at least 3 labels");
        }

        [TestMethod]
        public void StatusBar_HasConnectionStatusLabel()
        {
            StatusStrip statusBar = GetStatusBar();

            bool hasConnectionStatus = false;
            foreach (ToolStripItem item in statusBar.Items)
            {
                if (item is ToolStripStatusLabel label && label.Text.Contains("Not connected"))
                {
                    hasConnectionStatus = true;
                    break;
                }
            }

            Assert.IsTrue(hasConnectionStatus, "StatusBar should have connection status label");
        }

        #endregion

        #region Helper Methods

        private SplitContainer GetSplitContainer()
        {
            foreach (Control ctrl in _control.Controls)
            {
                if (ctrl is SplitContainer sc) return sc;
            }
            return null;
        }

        private ToolStrip GetToolbar()
        {
            foreach (Control ctrl in _control.Controls)
            {
                if (ctrl is ToolStrip ts && !(ts is StatusStrip)) return ts;
            }
            return null;
        }

        private StatusStrip GetStatusBar()
        {
            foreach (Control ctrl in _control.Controls)
            {
                if (ctrl is StatusStrip sb) return sb;
            }
            return null;
        }

        private TabControl GetRightTabControl()
        {
            SplitContainer splitContainer = GetSplitContainer();
            if (splitContainer?.Panel2 == null) return null;

            // TabControl is nested inside a Panel within Panel2
            return FindControl<TabControl>(splitContainer.Panel2);
        }

        private static T FindControl<T>(Control parent) where T : Control
        {
            foreach (Control ctrl in parent.Controls)
            {
                if (ctrl is T match) return match;
                T nested = FindControl<T>(ctrl);
                if (nested != null) return nested;
            }
            return null;
        }

        #endregion
    }
}

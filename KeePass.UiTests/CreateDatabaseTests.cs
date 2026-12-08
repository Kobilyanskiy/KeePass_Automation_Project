using System.Diagnostics;
using Allure.Net.Commons;
using Allure.Net.Commons.Attributes;
using Allure.NUnit;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Capturing;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.Core.Tools;
using FlaUI.UIA3;

namespace KeePass.UiTests;

[AllureNUnit]
[AllureSuite("KeePass UI")]
[AllureFeature("Database")]
public class CreateDatabaseTests
{
    // Locally: C:\tools\KeePass. On CI the workflow sets KEEPASS_EXE to the unpacked portable KeePass.
    private static readonly string KeePassExe =
        Environment.GetEnvironmentVariable("KEEPASS_EXE") is { Length: > 0 } exe ? exe : @"C:\tools\KeePass\KeePass.exe";
    private Application _app = null!;
    private UIA3Automation _automation = null!;
    private ConditionFactory _cf = null!;
    private string _dbPath = null!;

    [SetUp]
    public void SetUp()
    {
    foreach (var p in Process.GetProcessesByName("KeePass")) p.Kill();
    var dir = Path.Combine(Path.GetDirectoryName(KeePassExe)!, "TestData");
    Directory.CreateDirectory(dir);
    _dbPath = Path.Combine(dir, $"new_{Guid.NewGuid():N}.kdbx");
    _automation = new UIA3Automation();
    _cf = _automation.ConditionFactory;
    _app = Application.Launch(KeePassExe);
    }

    [Test]
    [AllureStory("Create a new database")]
    [AllureSeverity(SeverityLevel.critical)]
    [AllureDescription("Creates a database through the UI with a master password, saves it and checks the .kdbx file on disk.")]
    public void CreateNewDatabase_WithMasterPassword()
    {
        var main = _app.GetMainWindow(_automation);
        var toolbar = main.FindFirstDescendant(_cf.ByAutomationId("m_toolMain"));

        AllureApi.Step("Click 'New Database' and confirm the info dialog", () =>
        {
            toolbar.FindFirstChild(_cf.ByControlType(ControlType.Button).And(_cf.ByName("New Database")))
                .AsButton().Click();

            var info = WaitForWindow(main, "KeePass");
            info.FindFirstDescendant(_cf.ByAutomationId("CommandButton_1").And(_cf.ByName("OK")))
                .AsButton().Click();
        });

        AllureApi.Step($"Save the new database as {Path.GetFileName(_dbPath)}", () =>
        {
            var createModal = WaitForWindow(main, "Create New Database");
            // Edit "1001" inside FileNameControlHost. Must be typed: setting .Text via ValuePattern
            // changes the field visually, but the dialog ignores it and saves as the default "Database.kdbx"
            var fileName = createModal.FindFirstDescendant(_cf.ByControlType(ControlType.Edit).And(_cf.ByAutomationId("1001")))
                .AsTextBox();
            fileName.Focus();
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
            Keyboard.Type(_dbPath);
            Assert.That(Retry.WhileFalse(() => fileName.Text == _dbPath, TimeSpan.FromSeconds(3)).Result, Is.True,
                $"File name field contains '{fileName.Text}' instead of the path");
            // Button only: files in the list also have AutomationId "1"
            createModal.FindFirstDescendant(_cf.ByControlType(ControlType.Button).And(_cf.ByAutomationId("1")))
                .AsButton().Invoke();
        });

        AllureApi.Step("Set the master password", () =>
        {
            var keyDialog = WaitForWindow(main, "Create Master Key");
            keyDialog.FindFirstDescendant(_cf.ByAutomationId("m_tbPassword")).AsTextBox().Enter("MasterPassword");
            keyDialog.FindFirstDescendant(_cf.ByAutomationId("m_tbRepeatPassword")).AsTextBox().Enter("MasterPassword");
            keyDialog.FindFirstDescendant(_cf.ByAutomationId("m_btnOK")).AsButton().Click();

            // KeePass treats "MasterPassword" as weak and asks for confirmation: "Yes" button has AutomationId "6"
            Retry.WhileNull(
                () => keyDialog.FindFirstDescendant(_cf.ByControlType(ControlType.Button).And(_cf.ByAutomationId("6"))),
                TimeSpan.FromSeconds(5)).Result
                ?.AsButton().Click();
        });

        AllureApi.Step("Confirm database settings and skip the emergency sheet", () =>
        {
            var configDialog = WaitForWindow(main, "Configure New Database");
            configDialog.FindFirstDescendant(_cf.ByAutomationId("m_btnOK")).AsButton().Click();

            var emergency = WaitForWindow(main, "KeePass");
            emergency.FindFirstDescendant(_cf.ByAutomationId("CommandLink_2")).AsButton().Click();
        });

        AllureApi.Step("Check the database is opened and save it", () =>
        {
            // A new database stays unsaved (title "name.kdbx* - KeePass") until Save
            var expectedTitle = Path.GetFileName(_dbPath);
            Assert.That(Retry.WhileFalse(() => main.Title.Contains(expectedTitle), TimeSpan.FromSeconds(5)).Result, Is.True,
                $"Main window title is '{main.Title}', expected it to contain '{expectedTitle}'");
            toolbar.FindFirstChild(_cf.ByControlType(ControlType.Button).And(_cf.ByName("Save Database")))
                .AsButton().Click();
        });

        AllureApi.Step("Check the .kdbx file exists and is not empty", () =>
        {
            var created = Retry.WhileFalse(() => File.Exists(_dbPath), TimeSpan.FromSeconds(10)).Result;
            Assert.That(created, Is.True, $"Database file was not created: {_dbPath}");
            Assert.That(new FileInfo(_dbPath).Length, Is.GreaterThan(0), "Database file is empty");
        });
    }
    private Window WaitForWindow(Window main, string title) =>
    Retry.WhileNull(
        () =>
            main.FindFirstChild(_cf.ByControlType(ControlType.Window).And(_cf.ByName(title)))?.AsWindow()
            ?? _app.GetAllTopLevelWindows(_automation)
                   .FirstOrDefault(w => w.Title.Contains(title) && !w.Equals(main)),
        TimeSpan.FromSeconds(10)).Result
    ?? throw new Exception($"Window '{title}' did not appear");

    [TearDown]
    public void TearDown()
    {
        // On failure keep a screenshot of the screen: on CI it is the only way to see which dialog got stuck
        if (TestContext.CurrentContext.Result.Outcome.Status == NUnit.Framework.Interfaces.TestStatus.Failed)
        {
            var shot = Path.Combine(TestContext.CurrentContext.WorkDirectory,
                $"{TestContext.CurrentContext.Test.Name}_{DateTime.Now:HHmmss}.png");
            Capture.Screen().ToFile(shot);
            TestContext.AddTestAttachment(shot);
            AllureApi.AddAttachment("Screenshot on failure", "image/png", shot);
        }
        _app?.Close();
        _app?.Dispose();
        _automation?.Dispose();
        //if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}



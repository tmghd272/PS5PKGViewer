using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using IronSoftware.Drawing;
using MsBox.Avalonia;
using MsBox.Avalonia.Enums;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using static PS5PKGReader.PKGReader;
using static PS5PKGReader.PS5ParamClass;

namespace PS5PKGReader
{

#pragma warning disable CS0618 // Type or member is obsolete

    public partial class PkgView : UserControl
    {
        public PkgView()
        {
            InitializeComponent();

            // keep window title / tree root / status bar in sync with the info text
            foreach (var Block in new[] { GameTitleTextBlock, GameIDTextBlock, GameVersionTextBlock, GameRequiredFirmwareTextBlock })
            {
                Block.PropertyChanged += (s, e) =>
                {
                    if (e.Property == TextBlock.TextProperty)
                        RefreshChrome();
                };
            }

            // audio player
            AudioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            AudioTimer.Tick += AudioTimer_Tick;
            AudioSeekSlider.PropertyChanged += (s, e) =>
            {
                if (e.Property == Slider.ValueProperty && !SeekSliderUpdating && Audio != null)
                    Audio.Seek(AudioSeekSlider.Value);
            };
            AudioVolumeSlider.PropertyChanged += (s, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                    Audio?.SetVolume((float)AudioVolumeSlider.Value);
            };

            RefreshRecentFiles();
        }

        /// <summary>File loaded in this tab, empty when the tab is blank.</summary>
        public string FilePath => LoadedPKGPath;

        public event Action<PkgView>? HeaderChanged;

        public string TabTitle => !PKGLoaded ? "New Tab"
            : !string.IsNullOrWhiteSpace(GameTitleTextBlock.Text) ? GameTitleTextBlock.Text!
            : Path.GetFileName(LoadedPKGPath);

        private MainWindow? Host => TopLevel.GetTopLevel(this) as MainWindow;

        // the menu is moved up into the window, so the view alone may not be attached yet
        private Window? HostWindow => TopLevel.GetTopLevel(this) as Window;

        public List<PS5PKGRootFile> PFSImageRootFiles = [];
        public List<PS5PKGRootDirectory> PFSImageRootDirectories = [];
        public List<PS5PKGRootFile> PFSImageURootFiles = [];
        public List<PS5PKGRootFile> NestedImageRootFiles = [];
        public List<PS5PKGRootDirectory> NestedImageRootDirectories = [];
        public List<PS5PKGRootFile> NestedImageURootFiles = [];

        private string CurrentParamJSON = "";
        private XDocument? CurrentConfigurationXML = null;
        private AnyBitmap? CurrentIcon0 = null;
        private AnyBitmap? CurrentPic0 = null;
        private byte[]? CurrentSnd0 = null;
        private List<PS5PKG.MetaPKGEntry> CurrentMetaEntries = [];
        private string CurrentPKGPath = "";
        private List<(string VPath, PS5PKG.MetaPKGEntry Entry)> MetaFiles = [];
        private Dictionary<string, TreeViewItem> MetaTreeNodes = [];
        private TreeViewItem? MetaRootNode = null;
        private string CurrentFolder = "";
        private string CurrentPKGKind = "";
        private string LoadedPKGPath = "";
        private string CurrentVersionFileUri = "";
        private string StatusCounts = "";
        private string StatusExtra = "";
        private string StatusFile = "";
        private bool SuppressTreeEvents = false;
        private bool ShowInternalEntries = false;
        private bool PKGLoaded = false;
        private AudioPlayerService? Audio = null;
        private DispatcherTimer? AudioTimer = null;
        private bool SeekSliderUpdating = false;
        private int PreviewVersion = 0;
        private int LoadVersion = 0;
        private List<PS5PKG.MetaPKGEntry> RawRegions = [];
        private List<PS5PKG.MetaPKGEntry> NestedListing = [];
        private string FpkgError = "";

        private async void BrowsePKGFileButton_Click(object sender, RoutedEventArgs e)
        {
            if (HostWindow is not Window window)
                return;


            var newOpenFileDialog = new OpenFileDialog() { Title = "Select a PS5 PKG file :", AllowMultiple = true, Filters = [new FileDialogFilter() { Name = "PKG files", Extensions = { "pkg" } }] };
            var selectedFile = await newOpenFileDialog.ShowAsync(window);

            if (selectedFile is null || selectedFile.Length == 0)
                return;

            Host?.OpenFiles(selectedFile);
        }

        public async void LoadPKGFile(string pkgPath)
        {
            if (!string.IsNullOrEmpty(pkgPath))
            {
                SelectedPKGFileTextBox.Text = pkgPath;

                // Reset
                PKGContentListBox.Items.Clear();
                PKGScenariosListBox.Items.Clear();
                PKGChunksListBox.Items.Clear();
                PKGOutersListBox.Items.Clear();

                PFSImageRootFiles.Clear();
                PFSImageRootDirectories.Clear();
                PFSImageURootFiles.Clear();
                NestedImageRootFiles.Clear();
                NestedImageRootDirectories.Clear();
                NestedImageURootFiles.Clear();

                PKGIconImage.Source = null;
                CurrentParamJSON = "";
                CurrentConfigurationXML = null;
                CurrentIcon0 = null;
                CurrentPic0 = null;
                CurrentSnd0 = null;
                CurrentMetaEntries = [];
                CurrentPKGPath = "";
                LoadedPKGPath = pkgPath;
                FpkgError = "";
                PKGLoaded = true;
                PropertiesMenuItem.IsEnabled = true;
                ExtractContentsMenuItem.IsEnabled = true;
                int ThisLoad = ++LoadVersion;
                MetaFiles = [];
                MetaTreeNodes = [];
                MetaRootNode = null;
                CurrentFolder = "";
                MetaTreeView.Items.Clear();
                ClearMetaPreview();
                MetaFilesListBox.ItemsSource = null;
                MetaSearchTextBox.Text = "";
                ExportFilesMenuItem.Items.Clear();
                ExportFilesMenuItem.IsEnabled = false;
                GameTitleTextBlock.Text = "";
                GameIDTextBlock.Text = "";
                GameRegionTextBlock.Text = "";
                GameVersionTextBlock.Text = "";
                GameContentIDTextBlock.Text = "";
                GameCategoryTextBlock.Text = "";
                GameSizeTextBlock.Text = "";
                GameRequiredFirmwareTextBlock.Text = "";
                EmptyStatePanel.IsVisible = false;
                InfoPanel.IsVisible = true;
                ViewContentsMenuItem.IsEnabled = false;
                ViewEntriesMenuItem.IsChecked = true;
                HideListBoxes();
                CurrentListViewTitleTextBlock.IsVisible = false; // nothing is listed until loading finishes
                CurrentPKGKind = "";
                CurrentVersionFileUri = "";
                StatusCounts = "";
                StatusFile = Path.GetFileName(pkgPath);
                StatusExtra = "Loading...";
                UpdateStatus();
                HeaderChanged?.Invoke(this);
                ExportEntryButton.IsEnabled = false;
                ExportAllEntriesButton.IsEnabled = false;
                ShowPKGPFSImageFilesButton.IsEnabled = false;
                ShowPKGNestedImageFilesButton.IsEnabled = false;
                ShowPKGPFSImageDirectoriesButton.IsEnabled = false;
                ShowPKGNestedImageDirectoriesButton.IsEnabled = false;
                ShowPKGEntriesButton.IsEnabled = false;
                ShowPKGScenariosButton.IsEnabled = false;
                ShowPKGChunksButton.IsEnabled = false;
                ShowPKGOutersButton.IsEnabled = false;
                ExportConfigurationXMLButton.IsEnabled = false;
                ExportParamJSONButton.IsEnabled = false;
                ExportIcon0PNGButton.IsEnabled = false;
                ExportPic0Button.IsEnabled = false;
                ExportSnd0Button.IsEnabled = false;

                // Determine PS5 PKG
                var PKGType = PS5PKG.GetPKGType(pkgPath);

                // Content viewer for every PKG type that contains a \x7FCNT container (sc, retail, debug)
                if (PKGType != null)
                {
                    AddRecentFile(pkgPath);
                    CurrentPKGKind = PKGType switch
                    {
                        PS5PKG.PKGType.Meta => "System Content",
                        PS5PKG.PKGType.FullRetail => "Retail",
                        PS5PKG.PKGType.FullDebug => "Fake",
                        _ => ""
                    };
                    try { CurrentMetaEntries = await Task.Run(() => PS5PKG.GetMetaPKGEntries(pkgPath)); }
                    catch { CurrentMetaEntries = []; }

                    if (ThisLoad != LoadVersion)
                        return;

                    if (CurrentMetaEntries.Count > 0)
                        CurrentPKGPath = pkgPath;
                }

                // Debug PKGs without the old <package-configuration> block are read like retail PKGs
                bool UseContainerForDebug = PKGType == PS5PKG.PKGType.FullDebug && CurrentMetaEntries.Count > 0 && !await Task.Run(() => PS5PKG.HasPackageConfigXml(pkgPath));

                if (ThisLoad != LoadVersion)
                    return;

                if (PKGType != null)
                {
                    if (PKGType == PS5PKG.PKGType.Meta | PKGType == PS5PKG.PKGType.FullRetail | UseContainerForDebug)
                    {
                        var (ParamData, RawParamData) = await Task.Run(() => PS5PKG.GetRetailPKGParamJSON(pkgPath));
                        var (PKGBackgrounds, PKGIcons) = CurrentMetaEntries.Count > 0
                            ? await Task.Run(() => PS5PKG.GetPNGsFromEntries(pkgPath, CurrentMetaEntries))
                            : await Task.Run(() => PS5PKG.GetRetailPKGPNGs(pkgPath));

                        if (ThisLoad != LoadVersion)
                            return;

                        if (ParamData != null && RawParamData != null)
                        {
                            CurrentParamJSON = RawParamData;
                            ExportParamJSONButton.IsEnabled = true;

                            var NewPS5Game = new PS5Game();
                            if (ParamData.TitleId != null)
                            {
                                NewPS5Game.GameID = "Title ID: " + ParamData.TitleId;
                                NewPS5Game.GameRegion = "Region: " + PS5Game.GetGameRegion(ParamData.TitleId, ParamData.ContentId ?? PS5PKG.GetContainerContentId(pkgPath));
                                CurrentVersionFileUri = (ParamData.VersionFileUri ?? "").Trim('\0', ' ', '\r', '\n', '\t');
                            }

                            bool NonENUSTitle = false;
                            if (ParamData.LocalizedParameters!.EnUS != null)
                            {
                                NewPS5Game.GameTitle = ParamData.LocalizedParameters.EnUS.TitleName;
                            }
                            else
                            {
                                NonENUSTitle = true;
                            }
                            if (ParamData.LocalizedParameters.DeDE != null)
                            {
                                NewPS5Game.DEGameTitle = ParamData.LocalizedParameters.DeDE.TitleName;
                            }
                            if (ParamData.LocalizedParameters.FrFR != null)
                            {
                                NewPS5Game.FRGameTitle = ParamData.LocalizedParameters.FrFR.TitleName;
                            }
                            if (ParamData.LocalizedParameters.ItIT != null)
                            {
                                NewPS5Game.ITGameTitle = ParamData.LocalizedParameters.ItIT.TitleName;
                            }
                            if (ParamData.LocalizedParameters.EsES != null)
                            {
                                NewPS5Game.ESGameTitle = ParamData.LocalizedParameters.EsES.TitleName;
                            }
                            if (ParamData.LocalizedParameters.JaJP != null)
                            {
                                NewPS5Game.JPGameTitle = ParamData.LocalizedParameters.JaJP.TitleName;
                            }
                            if (NonENUSTitle)
                            {
                                NewPS5Game.GameTitle = GetAlternativeGameTitle(ParamData);
                            }

                            if (ParamData.ContentId != null)
                            {
                                NewPS5Game.GameContentID = "Content ID: " + ParamData.ContentId;
                            }

                            NewPS5Game.GameCategory = "Type: " + PS5PKG.GetPackageTypeText(ParamData.ApplicationCategoryType, PS5PKG.GetContainerInfo(pkgPath), PKGType == PS5PKG.PKGType.Meta, pkgPath);

                            long PS5GameSize = new FileInfo(pkgPath).Length;
                            NewPS5Game.GameSize = $"Size: {HumanReadableBytes(PS5GameSize)}";

                            if (ParamData.ContentVersion != null)
                            {
                                NewPS5Game.GameVersion = "Version: " + ParamData.ContentVersion;
                            }
                            if (ParamData.RequiredSystemSoftwareVersion != null)
                            {
                                NewPS5Game.GameRequiredFirmware = "Required Firmware: " + ParamData.RequiredSystemSoftwareVersion.Replace("0x", "").Insert(2, ".").Insert(5, ".").Insert(8, ".").Remove(11, 8);
                            }

                            GameTitleTextBlock.IsVisible = true;
                            GameIDTextBlock.IsVisible = true;
                            GameRegionTextBlock.IsVisible = true;
                            GameVersionTextBlock.IsVisible = true;
                            GameContentIDTextBlock.IsVisible = true;
                            GameCategoryTextBlock.IsVisible = true;
                            GameSizeTextBlock.IsVisible = true;
                            GameRequiredFirmwareTextBlock.IsVisible = true;

                            GameTitleTextBlock.Text = NewPS5Game.GameTitle;
                            GameIDTextBlock.Text = NewPS5Game.GameID;
                            GameRegionTextBlock.Text = NewPS5Game.GameRegion;
                            GameVersionTextBlock.Text = NewPS5Game.GameVersion;
                            GameContentIDTextBlock.Text = NewPS5Game.GameContentID;
                            GameCategoryTextBlock.Text = NewPS5Game.GameCategory;
                            GameSizeTextBlock.Text = NewPS5Game.GameSize;
                            GameRequiredFirmwareTextBlock.Text = NewPS5Game.GameRequiredFirmware;
                        }

                        if (PKGIcons.Count > 0)
                        {
                            var icon0Data = PKGIcons[0].FileData;
                            if (icon0Data != null && icon0Data.Length > 0)
                            {
                                AnyBitmap Icon0BitmapImage = AnyBitmap.FromBytes(icon0Data, true);
                                PKGIconImage.Source = AnyBitmapToIImage(Icon0BitmapImage);
                                CurrentIcon0 = Icon0BitmapImage;
                                ExportIcon0PNGButton.IsEnabled = true;
                            }
                        }

                        if (PKGBackgrounds.Count > 0)
                        {
                            var pic0Data = PKGBackgrounds[0].FileData;
                            AnyBitmap Pic0BitmapImage = AnyBitmap.FromBytes(pic0Data, true);
                            CurrentPic0 = Pic0BitmapImage;
                            ExportPic0Button.IsEnabled = true;
                        }

                        byte[]? RetailSnd0 = null;
                        var Snd0Entry = CurrentMetaEntries.FirstOrDefault(en => en.Id == 0x1240 || en.Name.Equals("snd0.at9", StringComparison.OrdinalIgnoreCase));
                        if (Snd0Entry != null)
                        {
                            try
                            {
                                var Snd0Data = PS5PKG.ReadMetaPKGEntry(pkgPath, Snd0Entry);
                                if (Snd0Data.Length > 12 && Snd0Data[0] == 'R' && Snd0Data[1] == 'I' && Snd0Data[2] == 'F' && Snd0Data[3] == 'F')
                                    RetailSnd0 = Snd0Data;
                            }
                            catch { }
                        }
                        if (RetailSnd0 == null && CurrentMetaEntries.Count == 0)
                            RetailSnd0 = PS5PKG.GetRetailPKGSnd0(pkgPath, PKGType);
                        if (RetailSnd0 != null && RetailSnd0.Length > 0)
                        {
                            CurrentSnd0 = RetailSnd0;
                            ExportSnd0Button.IsEnabled = true;
                        }

                        if (ParamData == null && PKGIcons.Count == 0 && PKGBackgrounds.Count == 0)
                        {
                            var box = Popup("No Metadata found", "Selected PKG could not be read and might be corrupt.", ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Error);
                            await box.ShowWindowAsync();
                        }
                    }
                }

                // the file list can take a while, so it is read after the title and artwork are shown
                if (PKGType != null)
                {
                    if (CurrentMetaEntries.Count > 0)
                    {
                        CurrentPKGPath = pkgPath;

                        // the game's own file tree (names and sizes), debug packages only:
                        // read from the inner image, or from the package XML if that fails
                        NestedListing = [];
                        if (PKGType == PS5PKG.PKGType.FullDebug)
                        {
                            string Error = "";
                            if (FpkgReader.ReadEncrypted)
                            {
                                try { NestedListing = await Task.Run(() => FpkgReader.ListFiles(pkgPath)); }
                                catch (Exception ex) { Error = "Inner image not read: " + ex.Message; }
                            }

                            if (NestedListing.Count == 0)
                            {
                                try { NestedListing = await Task.Run(() => PS5PKG.GetNestedImageListing(pkgPath)); }
                                catch { NestedListing = []; }
                            }

                            if (ThisLoad != LoadVersion)
                                return;

                            FpkgError = Error;
                        }

                        ShowMetaView();
                    }
                }

                if (PKGType == null)
                {
                    StatusExtra = "Not a recognized PS5 PKG";
                    UpdateStatus();
                }
                else
                {
                    StatusExtra = FpkgError;
                    UpdateStatus();
                }
                if (PKGType != null)
                {
                    if (PKGType == PS5PKG.PKGType.FullDebug && !UseContainerForDebug)
                    {
                        string ExtractedPKGConfigurationData = "";
                        string PKGConfigurationStartString = "<package-configuration version=\"1.0\" type=\"package-info\">";
                        string PKGConfigurationEndString = "</package-configuration>";

                        byte[] PKGConfigurationStartBytes = Encoding.UTF8.GetBytes(PKGConfigurationStartString);
                        byte[] PKGConfigurationEndBytes = Encoding.UTF8.GetBytes(PKGConfigurationEndString);

                        long PKGConfigurationStartOffset = -1;
                        long PKGConfigurationEndOffset = -1;

                        // 1. Get the PKG configuration
                        using (var NewFileStream = new FileStream(pkgPath, FileMode.Open, FileAccess.Read))
                        {
                            var buffer = new byte[4097];
                            long fileLength = NewFileStream.Length;
                            long totalBytesRead = fileLength;

                            // Read backwards to find the end string first
                            while (totalBytesRead > 0L)
                            {
                                int bytesRead = (int)Math.Min(buffer.Length, totalBytesRead);
                                NewFileStream.Seek(totalBytesRead - bytesRead, SeekOrigin.Begin);
                                NewFileStream.ReadExactly(buffer, 0, bytesRead);
                                totalBytesRead -= bytesRead;

                                // Check buffer from end to start
                                bool exitWhile1 = false;
                                for (int i = bytesRead - 1; i >= 0; i -= 1)
                                {
                                    // Check for end string
                                    if (PKGConfigurationEndOffset == -1 && PS5PKG.MatchBytes(buffer, i, PKGConfigurationEndBytes))
                                    {
                                        PKGConfigurationEndOffset = totalBytesRead + i + PKGConfigurationEndBytes.Length;
                                    }

                                    // Check for start string
                                    if (PKGConfigurationStartOffset == -1 && PS5PKG.MatchBytes(buffer, i, PKGConfigurationStartBytes))
                                    {
                                        PKGConfigurationStartOffset = totalBytesRead + i;
                                    }

                                    if (PKGConfigurationStartOffset != -1 && PKGConfigurationEndOffset != -1)
                                    {
                                        exitWhile1 = true;
                                        break;
                                    }
                                }

                                if (exitWhile1)
                                {
                                    break;
                                }
                            }

                            if (PKGConfigurationStartOffset != -1 & PKGConfigurationEndOffset != -1 && PKGConfigurationEndOffset > PKGConfigurationStartOffset)
                            {
                                PKGConfigurationStartOffset -= PKGConfigurationStartBytes.Length;
                                PKGConfigurationEndOffset -= PKGConfigurationEndBytes.Length - 1;

                                // Calculate the size of the pkg configuration data
                                long PKGConfigurationDataSize = PKGConfigurationEndOffset - PKGConfigurationStartOffset;

                                // Move to the start offset
                                NewFileStream.Seek(PKGConfigurationStartOffset, SeekOrigin.Begin);

                                // Read the pkg configuration data
                                var data = new byte[((int)PKGConfigurationDataSize)];
                                NewFileStream.ReadExactly(data, 0, (int)PKGConfigurationDataSize);

                                // Convert the data to a XML string
                                ExtractedPKGConfigurationData = Encoding.UTF8.GetString(data);
                                ExtractedPKGConfigurationData = string.Concat("<?xml version=\"1.0\" encoding=\"utf-8\"?>", ExtractedPKGConfigurationData);
                            }
                        }

                        // 2. Process the retrieved PKG configuration data
                        if (!string.IsNullOrEmpty(ExtractedPKGConfigurationData))
                        {
                            // Load the XML file
                            XDocument PKGConfigurationXML = XDocument.Parse(ExtractedPKGConfigurationData);
                            CurrentConfigurationXML = PKGConfigurationXML;

                            if (PKGConfigurationXML != null)
                            {
                                ExportConfigurationXMLButton.IsEnabled = true;

                                // Get the PKG config values
                                var PKGConfig = PKGConfigurationXML.Element("config");
                                if (PKGConfig != null)
                                {
                                    string PKGConfigVersion = PKGConfig.Attribute("version")?.Value ?? "";
                                    string PKGConfigMetadata = PKGConfig.Attribute("metadata")?.Value ?? "";
                                    string PKGConfigPrimary = PKGConfig.Attribute("primary")?.Value ?? "";
                                }
                                string PKGConfigContentID = PKGConfigurationXML.Descendants("config").First().Element("content-id")?.Value ?? "";
                                string PKGConfigPrimaryID = PKGConfigurationXML.Descendants("config").First().Element("primary-id")?.Value ?? "";
                                string PKGConfigLongName = PKGConfigurationXML.Descendants("config").First().Element("longname")?.Value ?? "";
                                string PKGConfigRequiredSystemVersion = PKGConfigurationXML.Descendants("config").First().Element("required-system-version")?.Value ?? "";
                                string PKGConfigDRMType = PKGConfigurationXML.Descendants("config").First().Element("drm-type")?.Value ?? "";
                                string PKGConfigContentType = PKGConfigurationXML.Descendants("config").First().Element("content-type")?.Value ?? "";
                                string PKGConfigApplicationType = PKGConfigurationXML.Descendants("config").First().Element("application-type")?.Value ?? "";
                                string PKGConfigNumberOfImages = PKGConfigurationXML.Descendants("config").First().Element("num-of-images")?.Value ?? "";
                                string PKGConfigSize = PKGConfigurationXML.Descendants("config").First().Element("package-size")?.Value ?? "";
                                string PKGConfigVersionDate = PKGConfigurationXML.Descendants("config").First().Element("version-date")?.Value ?? "";
                                string PKGConfigVersionHash = PKGConfigurationXML.Descendants("config").First().Element("version-hash")?.Value ?? "";

                                // Get the PKG digests
                                var PKGDigests = PKGConfigurationXML.Element("digests");
                                if (PKGDigests != null)
                                {
                                    string PKGDigestsVersion = PKGDigests.Attribute("version")?.Value ?? "";
                                    string PKGDigestsMajorParamVersion = PKGDigests.Attribute("major-param-version")?.Value ?? "";
                                }
                                string PKGContentDigest = PKGConfigurationXML.Descendants("digests").First().Element("content-digest")?.Value ?? "";
                                string PKGGameDigest = PKGConfigurationXML.Descendants("digests").First().Element("game-digest")?.Value ?? "";
                                string PKGHeaderDigest = PKGConfigurationXML.Descendants("digests").First().Element("header-digest")?.Value ?? "";
                                string PKGSystemDigest = PKGConfigurationXML.Descendants("digests").First().Element("system-digest")?.Value ?? "";
                                string PKGParamDigest = PKGConfigurationXML.Descendants("digests").First().Element("param-digest")?.Value ?? "";
                                string PKGDigest = PKGConfigurationXML.Descendants("digests").First().Element("package-digest")?.Value ?? "";

                                // Get the PKG params
                                string PKGParamApplicationDRMType = PKGConfigurationXML.Descendants("params").First().Element("applicationDrmType")?.Value ?? "";
                                string PKGParamContentID = PKGConfigurationXML.Descendants("params").First().Element("contentId")?.Value ?? "";
                                string PKGParamContentVersion = PKGConfigurationXML.Descendants("params").First().Element("contentVersion")?.Value ?? "";
                                string PKGParamMasterVersion = PKGConfigurationXML.Descendants("params").First().Element("masterVersion")?.Value ?? "";
                                string PKGParamRequiredSystemVersion = PKGConfigurationXML.Descendants("params").First().Element("requiredSystemSoftwareVersion")?.Value ?? "";
                                string PKGParamSDKVersion = PKGConfigurationXML.Descendants("params").First().Element("sdkVersion")?.Value ?? "";
                                string PKGParamTitleName = PKGConfigurationXML.Descendants("params").First().Element("titleName")?.Value ?? "";

                                // Get the PKG container information
                                string PKGContainerSize = PKGConfigurationXML.Descendants("container").First().Element("container-size")?.Value ?? "";
                                string PKGContainerMandatorySize = PKGConfigurationXML.Descendants("container").First().Element("mandatory-size")?.Value ?? "";
                                string PKGContainerBodyOffset = PKGConfigurationXML.Descendants("container").First().Element("body-offset")?.Value ?? "";
                                string PKGContainerBodySize = PKGConfigurationXML.Descendants("container").First().Element("body-size")?.Value ?? "";
                                string PKGContainerBodyDigest = PKGConfigurationXML.Descendants("container").First().Element("body-digest")?.Value ?? "";
                                string PKGContainerPromoteSize = PKGConfigurationXML.Descendants("container").First().Element("promote-size")?.Value ?? "";

                                // Get the PKG mount image
                                string PKGMountImagePFSOffsetAlign = PKGConfigurationXML.Descendants("mount-image").First().Element("pfs-offset-align")?.Value ?? "";
                                string PKGMountImagePFSSizeAlign = PKGConfigurationXML.Descendants("mount-image").First().Element("pfs-size-align")?.Value ?? "";
                                string PKGMountImagePFSImageOffset = PKGConfigurationXML.Descendants("mount-image").First().Element("pfs-image-offset")?.Value ?? "";
                                string PKGMountImagePFSImageSize = PKGConfigurationXML.Descendants("mount-image").First().Element("pfs-image-size")?.Value ?? "";
                                string PKGMountImageFixedInfoSize = PKGConfigurationXML.Descendants("mount-image").First().Element("fixed-info-size")?.Value ?? "";
                                string PKGMountImagePFSImageSeed = PKGConfigurationXML.Descendants("mount-image").First().Element("pfs-image-seed")?.Value ?? "";
                                string PKGMountImageSBlockDigest = PKGConfigurationXML.Descendants("mount-image").First().Element("sblock-digest")?.Value ?? "";
                                string PKGMountImageFixedInfoDigest = PKGConfigurationXML.Descendants("mount-image").First().Element("fixed-info-digest")?.Value ?? "";
                                string PKGMountImageOffset = PKGConfigurationXML.Descendants("mount-image").First().Element("mount-image-offset")?.Value ?? "";
                                string PKGMountImageSize = PKGConfigurationXML.Descendants("mount-image").First().Element("mount-image-size")?.Value ?? "";
                                string PKGMountImageContainerOffset = PKGConfigurationXML.Descendants("mount-image").First().Element("container-offset")?.Value ?? "";
                                string PKGMountImageSupplementalOffset = PKGConfigurationXML.Descendants("mount-image").First().Element("supplemental-offset")?.Value ?? "";

                                // Get the PKG entries and add to PKGContentListView
                                var PKGEntries = PKGConfigurationXML.Descendants("entries").Descendants("entry");
                                if (PKGEntries != null)
                                {
                                    ShowPKGEntriesButton.IsEnabled = true;

                                    foreach (XElement PKGEntry in PKGEntries)
                                    {
                                        var NewPS5PKGEntry = new PS5PKGEntry() { EntryOffset = PKGEntry.Attribute("offset")?.Value ?? "", EntrySize = PKGEntry.Attribute("size")?.Value ?? "", EntryName = PKGEntry.Attribute("name")?.Value ?? "" };
                                        if (!MetaViewGrid.IsVisible)
                                        {
                                            PKGContentListBox.IsVisible = true;
                                            CurrentListViewTitleTextBlock.IsVisible = true;
                                        }
                                        PKGContentListBox.Items.Add(NewPS5PKGEntry);
                                    }
                                }

                                // Get the PKG chunkinfo
                                var PKGChunkInfo = PKGConfigurationXML.Element("chunkinfo");
                                if (PKGChunkInfo != null)
                                {
                                    string PKGChunkInfoSize = PKGChunkInfo.Attribute("size")?.Value ?? "";
                                    string PKGChunkInfoNested = PKGChunkInfo.Attribute("nested")?.Value ?? "";
                                    string PKGChunkInfoSDK = PKGChunkInfo.Attribute("sdk")?.Value ?? "";
                                    string PKGChunkInfoDisps = PKGChunkInfo.Attribute("disps")?.Value ?? "";
                                }
                                string PKGChunkInfoContentID = PKGConfigurationXML.Descendants("chunkinfo").First().Element("contentid")?.Value ?? "";
                                string PKGChunkInfoLanguages = PKGConfigurationXML.Descendants("chunkinfo").First().Element("languages")?.Value ?? "";

                                // Get the PKG chunkinfo scenarios
                                var PKGChunkInfoScenarios = PKGConfigurationXML.Descendants("chunkinfo").Descendants("scenarios").Descendants("scenario");
                                if (PKGChunkInfoScenarios != null)
                                {
                                    ShowPKGScenariosButton.IsEnabled = true;

                                    foreach (XElement PKGChunkInfoScenario in PKGChunkInfoScenarios)
                                    {
                                        var NewPS5PKGChunkInfoScenario = new PS5PKGScenario()
                                        {
                                            ScenarioID = PKGChunkInfoScenario.Attribute("id")?.Value ?? "",
                                            ScenarioType = PKGChunkInfoScenario.Attribute("type")?.Value ?? "",
                                            ScenarioName = PKGChunkInfoScenario.Attribute("name")?.Value ?? ""
                                        };
                                        PKGScenariosListBox.Items.Add(NewPS5PKGChunkInfoScenario);
                                    }
                                }

                                // Get the PKG chunkinfo chunks
                                var PKGChunkInfoChunks = PKGConfigurationXML.Element("chunks");
                                if (PKGChunkInfoChunks != null)
                                {
                                    string PKGChunkInfoChunksNum = PKGChunkInfoChunks.Attribute("num")?.Value ?? "";
                                    string PKGChunkInfoChunksDefault = PKGChunkInfoChunks.Attribute("default")?.Value ?? "";
                                }
                                var PKGChunkInfoChunksList = PKGConfigurationXML.Descendants("chunkinfo").Descendants("chunks").Descendants("chunk");
                                if (PKGChunkInfoChunksList != null)
                                {
                                    ShowPKGChunksButton.IsEnabled = true;

                                    foreach (XElement PKGChunkInfoChunk in PKGChunkInfoChunksList)
                                    {
                                        var NewPS5PKGChunkInfoChunk = new PS5PKGChunk()
                                        {
                                            ChunkID = PKGChunkInfoChunk.Attribute("id")?.Value ?? "",
                                            ChunkFlag = PKGChunkInfoChunk.Attribute("flag")?.Value ?? "",
                                            ChunkLocus = PKGChunkInfoChunk.Attribute("locus")?.Value ?? "",
                                            ChunkLanguage = PKGChunkInfoChunk.Attribute("language")?.Value ?? "",
                                            ChunkDisps = PKGChunkInfoChunk.Attribute("disps")?.Value ?? "",
                                            ChunkNum = PKGChunkInfoChunk.Attribute("num")?.Value ?? "",
                                            ChunkSize = PKGChunkInfoChunk.Attribute("size")?.Value ?? "",
                                            ChunkName = PKGChunkInfoChunk.Attribute("name")?.Value ?? "",
                                            ChunkValue = PKGChunkInfoChunk.Value
                                        };
                                        PKGChunksListBox.Items.Add(NewPS5PKGChunkInfoChunk);
                                    }
                                }

                                // Get the PKG chunkinfo outers
                                var PKGChunkInfoOuters = PKGConfigurationXML.Element("outers");
                                if (PKGChunkInfoOuters != null)
                                {
                                    string PKGChunkInfoOutersNum = PKGChunkInfoOuters.Attribute("num")?.Value ?? "";
                                    string PKGChunkInfoOutersOverlapped = PKGChunkInfoOuters.Attribute("overlapped")?.Value ?? "";
                                    string PKGChunkInfoOutersLanguageOverlapped = PKGChunkInfoOuters.Attribute("language-overlapped")?.Value ?? "";
                                }
                                var PKGChunkInfoOutersList = PKGConfigurationXML.Descendants("chunkinfo").Descendants("outers").Descendants("outer");
                                if (PKGChunkInfoOutersList != null)
                                {
                                    ShowPKGOutersButton.IsEnabled = true;

                                    foreach (XElement PKGChunkInfoOuter in PKGChunkInfoOutersList)
                                    {
                                        var NewPS5PKGOuter = new PS5PKGOuter()
                                        {
                                            OuterID = PKGChunkInfoOuter.Attribute("id")?.Value ?? "",
                                            OuterImage = PKGChunkInfoOuter.Attribute("image")?.Value ?? "",
                                            OuterOffset = PKGChunkInfoOuter.Attribute("offset")?.Value ?? "",
                                            OuterSize = PKGChunkInfoOuter.Attribute("size")?.Value ?? "",
                                            OuterChunks = PKGChunkInfoOuter.Attribute("chunks")?.Value ?? ""
                                        };
                                        PKGOutersListBox.Items.Add(NewPS5PKGOuter);
                                    }
                                }

                                // Get the PKG pfs image info
                                var PKGPFSImage = PKGConfigurationXML.Element("pfs-image");
                                if (PKGPFSImage != null)
                                {
                                    string PKGPFSImageVersion = PKGPFSImage.Attribute("version")?.Value ?? "";
                                    string PKGPFSImageReadOnly = PKGPFSImage.Attribute("readonly")?.Value ?? "";
                                    string PKGPFSImageOffset = PKGPFSImage.Attribute("offset")?.Value ?? "";
                                    string PKGPFSImageMetadata = PKGPFSImage.Attribute("metadata")?.Value ?? "";
                                }

                                // Get the PKG pfs image sblock info
                                var PKGPFSImageSBlock = PKGConfigurationXML.Descendants("sblock").FirstOrDefault();
                                if (PKGPFSImageSBlock != null)
                                {
                                    string PKGPFSImageSBlockSigned = PKGPFSImageSBlock.Attribute("signed")?.Value ?? "";
                                    string PKGPFSImageSBlockEncrypted = PKGPFSImageSBlock.Attribute("encrypted")?.Value ?? "";
                                    string PKGPFSImageSBlockIgnoreCase = PKGPFSImageSBlock.Attribute("ignore-case")?.Value ?? "";
                                    string PKGPFSImageSBlockIndexSize = PKGPFSImageSBlock.Attribute("index-size")?.Value ?? "";
                                    string PKGPFSImageSBlockBlocks = PKGPFSImageSBlock.Attribute("blocks")?.Value ?? "";
                                    string PKGPFSImageSBlockBackups = PKGPFSImageSBlock.Attribute("backups")?.Value ?? "";
                                }
                                var PKGPFSImageSBlockImageSize = PKGConfigurationXML.Descendants("sblock").FirstOrDefault()?.Element("image-size");
                                if (PKGPFSImageSBlockImageSize != null)
                                {
                                    string PKGPFSImageSBlockImageSizeBlockSize = PKGPFSImageSBlockImageSize.Attribute("block-size")?.Value ?? "";
                                    string PKGPFSImageSBlockImageSizeNum = PKGPFSImageSBlockImageSize.Attribute("num")?.Value ?? "";
                                    string PKGPFSImageSBlockImageSizeValue = PKGPFSImageSBlockImageSize.Value;
                                }
                                var PKGPFSImageSBlockSuperInode = PKGConfigurationXML.Descendants("sblock").FirstOrDefault()?.Element("super-inode");
                                if (PKGPFSImageSBlockSuperInode != null)
                                {
                                    string PKGPFSImageSBlockSuperInodeBlocks = PKGPFSImageSBlockSuperInode.Attribute("blocks")?.Value ?? "";
                                    string PKGPFSImageSBlockSuperInodeInodes = PKGPFSImageSBlockSuperInode.Attribute("inodes")?.Value ?? "";
                                    string PKGPFSImageSBlockSuperInodeRoot = PKGPFSImageSBlockSuperInode.Attribute("root")?.Value ?? "";
                                }
                                var PKGPFSImageSBlockInode = PKGConfigurationXML.Descendants("sblock").FirstOrDefault()?.Descendants("super-inode").FirstOrDefault()?.Element("inode");
                                if (PKGPFSImageSBlockInode != null)
                                {
                                    string PKGPFSImageSBlockInodeSize = PKGPFSImageSBlockInode.Attribute("size")?.Value ?? "";
                                    string PKGPFSImageSBlockInodeLinks = PKGPFSImageSBlockInode.Attribute("links")?.Value ?? "";
                                    string PKGPFSImageSBlockInodeMode = PKGPFSImageSBlockInode.Attribute("mode")?.Value ?? "";
                                    string PKGPFSImageSBlockInodeIMode = PKGPFSImageSBlockInode.Attribute("imode")?.Value ?? "";
                                    string PKGPFSImageSBlockInodeIndex = PKGPFSImageSBlockInode.Attribute("index")?.Value ?? "";
                                }
                                string PKGPFSImageSBlockSeed = PKGConfigurationXML.Descendants("sblock").FirstOrDefault()?.Element("seed")?.Value ?? "";
                                string PKGPFSImageSBlockICV = PKGConfigurationXML.Descendants("sblock").FirstOrDefault()?.Element("icv")?.Value ?? "";

                                // Get the PKG pfs image root info
                                var PKGPFSImageRoot = PKGConfigurationXML.Descendants("pfs-image").FirstOrDefault()?.Element("root");
                                if (PKGPFSImageRoot != null)
                                {
                                    string PKGPFSImageRootSize = PKGPFSImageRoot.Attribute("size")?.Value ?? "";
                                    string PKGPFSImageRootLinks = PKGPFSImageRoot.Attribute("links")?.Value ?? "";
                                    string PKGPFSImageRootIMode = PKGPFSImageRoot.Attribute("imode")?.Value ?? "";
                                    string PKGPFSImageRootIndex = PKGPFSImageRoot.Attribute("index")?.Value ?? "";
                                    string PKGPFSImageRootINode = PKGPFSImageRoot.Attribute("inode")?.Value ?? "";
                                    string PKGPFSImageRootName = PKGPFSImageRoot.Attribute("name")?.Value ?? "";
                                }

                                // Get the files in root
                                var PKGPFSImageRootFiles = PKGConfigurationXML.Descendants("pfs-image").FirstOrDefault()?.Descendants("root").FirstOrDefault()?.Descendants("file");
                                if (PKGPFSImageRootFiles != null)
                                {
                                    ShowPKGPFSImageFilesButton.IsEnabled = true;

                                    foreach (XElement PKGPFSImageRootFile in PKGPFSImageRootFiles)
                                    {
                                        if (PKGPFSImageRootFile != null)
                                        {
                                            PS5PKGRootFile NewPS5PKGRootFile = new()
                                            {
                                                FileSize = PKGPFSImageRootFile.Attribute("size")?.Value ?? "",
                                                FilePlain = PKGPFSImageRootFile.Attribute("plain")?.Value ?? "",
                                                FileCompression = PKGPFSImageRootFile.Attribute("comp")?.Value ?? "",
                                                FileIMode = PKGPFSImageRootFile.Attribute("imode")?.Value ?? "",
                                                FileIndex = PKGPFSImageRootFile.Attribute("index")?.Value ?? "",
                                                FileINode = PKGPFSImageRootFile.Attribute("inode")?.Value ?? "",
                                                FileName = PKGPFSImageRootFile.Attribute("name")?.Value ?? ""
                                            };

                                            PFSImageRootFiles.Add(NewPS5PKGRootFile);
                                        }
                                    }
                                }

                                // Get the directories in root
                                var PKGPFSImageRootDirectories = PKGConfigurationXML.Descendants("pfs-image").FirstOrDefault()?.Descendants("root").FirstOrDefault()?.Descendants("dir");
                                if (PKGPFSImageRootDirectories != null)
                                {
                                    ShowPKGPFSImageDirectoriesButton.IsEnabled = true;

                                    foreach (XElement PKGPFSImageRootDirectory in PKGPFSImageRootDirectories)
                                    {
                                        if (PKGPFSImageRootDirectory != null)
                                        {
                                            PS5PKGRootDirectory NewPS5PKGRootDirectory = new()
                                            {
                                                DirectorySize = PKGPFSImageRootDirectory.Attribute("size")?.Value ?? "",
                                                DirectoryLinks = PKGPFSImageRootDirectory.Attribute("links")?.Value ?? "",
                                                DirectoryIMode = PKGPFSImageRootDirectory.Attribute("imode")?.Value ?? "",
                                                DirectoryIndex = PKGPFSImageRootDirectory.Attribute("index")?.Value ?? "",
                                                DirectoryINode = PKGPFSImageRootDirectory.Attribute("inode")?.Value ?? "",
                                                DirectoryName = PKGPFSImageRootDirectory.Attribute("name")?.Value ?? ""
                                            };

                                            PFSImageRootDirectories.Add(NewPS5PKGRootDirectory);
                                        }
                                    }
                                }

                                // Get the files in uroot
                                var PKGPFSImageURootFiles = PKGConfigurationXML.Descendants("pfs-image").FirstOrDefault()?.Descendants("root").FirstOrDefault()?.Descendants("dir").FirstOrDefault()?.Descendants("file");
                                if (PKGPFSImageURootFiles != null)
                                {
                                    foreach (XElement PKGPFSImageURootFile in PKGPFSImageURootFiles)
                                    {
                                        if (PKGPFSImageURootFile != null)
                                        {
                                            PS5PKGRootFile NewPS5PKGURootFile = new()
                                            {
                                                FileSize = PKGPFSImageURootFile.Attribute("size")?.Value ?? "",
                                                FilePlain = PKGPFSImageURootFile.Attribute("plain")?.Value ?? "",
                                                FileCompression = PKGPFSImageURootFile.Attribute("comp")?.Value ?? "",
                                                FileIMode = PKGPFSImageURootFile.Attribute("imode")?.Value ?? "",
                                                FileIndex = PKGPFSImageURootFile.Attribute("index")?.Value ?? "",
                                                FileINode = PKGPFSImageURootFile.Attribute("inode")?.Value ?? "",
                                                FileName = PKGPFSImageURootFile.Attribute("name")?.Value ?? ""
                                            };

                                            PFSImageURootFiles.Add(NewPS5PKGURootFile);
                                        }
                                    }
                                }

                                // Get the PKG nested image info
                                var PKGNestedImage = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault();
                                if (PKGNestedImage != null)
                                {
                                    string PKGNestedImageVersion = PKGNestedImage.Attribute("version")?.Value ?? "";
                                    string PKGNestedImageReadOnly = PKGNestedImage.Attribute("readonly")?.Value ?? "";
                                    string PKGNestedImageOffset = PKGNestedImage.Attribute("offset")?.Value ?? "";
                                }

                                // Get the PKG nested image sblock info
                                var PKGNestedImageSBlock = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("sblock").FirstOrDefault();
                                if (PKGNestedImageSBlock != null)
                                {
                                    string PKGPFSImageSBlockSigned = PKGNestedImageSBlock.Attribute("signed")?.Value ?? "";
                                    string PKGPFSImageSBlockEncrypted = PKGNestedImageSBlock.Attribute("encrypted")?.Value ?? "";
                                    string PKGPFSImageSBlockIgnoreCase = PKGNestedImageSBlock.Attribute("ignore-case")?.Value ?? "";
                                    string PKGPFSImageSBlockIndexSize = PKGNestedImageSBlock.Attribute("index-size")?.Value ?? "";
                                    string PKGPFSImageSBlockBlocks = PKGNestedImageSBlock.Attribute("blocks")?.Value ?? "";
                                    string PKGPFSImageSBlockBackups = PKGNestedImageSBlock.Attribute("backups")?.Value ?? "";
                                }
                                var PKGNestedImageSBlockImageSize = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("sblock").FirstOrDefault()?.Element("image-size");
                                if (PKGNestedImageSBlockImageSize != null)
                                {
                                    string PKGPFSImageSBlockImageSizeBlockSize = PKGNestedImageSBlockImageSize.Attribute("block-size")?.Value ?? "";
                                    string PKGPFSImageSBlockImageSizeNum = PKGNestedImageSBlockImageSize.Attribute("num")?.Value ?? "";
                                    string PKGPFSImageSBlockImageSizeValue = PKGNestedImageSBlockImageSize.Value;
                                }
                                var PKGNestedImageSBlockSuperInode = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("sblock").FirstOrDefault()?.Element("super-inode");
                                if (PKGNestedImageSBlockSuperInode != null)
                                {
                                    string PKGPFSImageSBlockSuperInodeBlocks = PKGNestedImageSBlockSuperInode.Attribute("blocks")?.Value ?? "";
                                    string PKGPFSImageSBlockSuperInodeInodes = PKGNestedImageSBlockSuperInode.Attribute("inodes")?.Value ?? "";
                                    string PKGPFSImageSBlockSuperInodeRoot = PKGNestedImageSBlockSuperInode.Attribute("root")?.Value ?? "";
                                }
                                var PKGNestedImageSBlockInode = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("sblock").FirstOrDefault()?.Descendants("super-inode").FirstOrDefault()?.Element("inode");
                                if (PKGNestedImageSBlockInode != null)
                                {
                                    string PKGPFSImageSBlockInodeSize = PKGNestedImageSBlockInode.Attribute("size")?.Value ?? "";
                                    string PKGPFSImageSBlockInodeLinks = PKGNestedImageSBlockInode.Attribute("links")?.Value ?? "";
                                    string PKGPFSImageSBlockInodeMode = PKGNestedImageSBlockInode.Attribute("mode")?.Value ?? "";
                                    string PKGPFSImageSBlockInodeIMode = PKGNestedImageSBlockInode.Attribute("imode")?.Value ?? "";
                                    string PKGPFSImageSBlockInodeIndex = PKGNestedImageSBlockInode.Attribute("index")?.Value ?? "";
                                }

                                // Get the PKG nested image metadata
                                var PKGNestedImageMetadata = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("metadata").FirstOrDefault();
                                if (PKGNestedImageMetadata != null)
                                {
                                    string PKGNestedImageMetadataSize = PKGNestedImageMetadata.Attribute("size")?.Value ?? "";
                                    string PKGNestedImageMetadataPlain = PKGNestedImageMetadata.Attribute("plain")?.Value ?? "";
                                    string PKGNestedImageMetadataCompression = PKGNestedImageMetadata.Attribute("comp")?.Value ?? "";
                                    string PKGNestedImageMetadataOffset = PKGNestedImageMetadata.Attribute("offset")?.Value ?? "";
                                    string PKGNestedImageMetadataPOffset = PKGNestedImageMetadata.Attribute("poffset")?.Value ?? "";
                                    string PKGNestedImageMetadataAfid = PKGNestedImageMetadata.Attribute("afid")?.Value ?? "";
                                }

                                // Get the PKG nested image root info
                                var PKGNestedImageRoot = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Element("root");
                                if (PKGNestedImageRoot != null)
                                {
                                    string PKGPFSImageRootSize = PKGNestedImageRoot.Attribute("size")?.Value ?? "";
                                    string PKGPFSImageRootLinks = PKGNestedImageRoot.Attribute("links")?.Value ?? "";
                                    string PKGPFSImageRootIMode = PKGNestedImageRoot.Attribute("imode")?.Value ?? "";
                                    string PKGPFSImageRootIndex = PKGNestedImageRoot.Attribute("index")?.Value ?? "";
                                    string PKGPFSImageRootINode = PKGNestedImageRoot.Attribute("inode")?.Value ?? "";
                                    string PKGPFSImageRootName = PKGNestedImageRoot.Attribute("name")?.Value ?? "";
                                }

                                // Get the files in root
                                var PKGNestedImageRootFiles = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("root").FirstOrDefault()?.Descendants("file");
                                if (PKGNestedImageRootFiles != null)
                                {
                                    ShowPKGNestedImageFilesButton.IsEnabled = true;

                                    foreach (XElement PKGNestedImageRootFile in PKGNestedImageRootFiles)
                                    {
                                        PS5PKGRootFile NewPS5PKGRootFile = new() { FileSize = PKGNestedImageRootFile.Attribute("size")?.Value ?? "", FilePlain = PKGNestedImageRootFile.Attribute("plain")?.Value ?? "", FileCompression = PKGNestedImageRootFile.Attribute("comp")?.Value ?? "", FileIMode = PKGNestedImageRootFile.Attribute("imode")?.Value ?? "", FileIndex = PKGNestedImageRootFile.Attribute("index")?.Value ?? "", FileINode = PKGNestedImageRootFile.Attribute("inode")?.Value ?? "", FileName = PKGNestedImageRootFile.Attribute("name")?.Value ?? "" };
                                        NestedImageRootFiles.Add(NewPS5PKGRootFile);
                                    }
                                }

                                // Get the directories in root
                                var PKGNestedImageRootDirectories = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("root").FirstOrDefault()?.Descendants("dir");
                                if (PKGNestedImageRootDirectories != null)
                                {
                                    ShowPKGNestedImageDirectoriesButton.IsEnabled = true;

                                    foreach (XElement PKGNestedImageRootDirectory in PKGNestedImageRootDirectories)
                                    {
                                        PS5PKGRootDirectory NewPS5PKGRootDirectory = new() { DirectorySize = PKGNestedImageRootDirectory.Attribute("size")?.Value ?? "", DirectoryLinks = PKGNestedImageRootDirectory.Attribute("links")?.Value ?? "", DirectoryIMode = PKGNestedImageRootDirectory.Attribute("imode")?.Value ?? "", DirectoryIndex = PKGNestedImageRootDirectory.Attribute("index")?.Value ?? "", DirectoryINode = PKGNestedImageRootDirectory.Attribute("inode")?.Value ?? "", DirectoryName = PKGNestedImageRootDirectory.Attribute("name")?.Value ?? "" };
                                        NestedImageRootDirectories.Add(NewPS5PKGRootDirectory);
                                    }
                                }

                                // Get the files in uroot
                                var PKGNestedImageURootFiles = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("root").FirstOrDefault()?.Descendants("dir").FirstOrDefault()?.Descendants("file");
                                if (PKGNestedImageURootFiles != null)
                                {
                                    foreach (XElement PKGNestedImageURootFile in PKGNestedImageURootFiles)
                                    {
                                        PS5PKGRootFile NewPS5PKGURootFile = new() { FileSize = PKGNestedImageURootFile.Attribute("size")?.Value ?? "", FilePlain = PKGNestedImageURootFile.Attribute("plain")?.Value ?? "", FileCompression = PKGNestedImageURootFile.Attribute("comp")?.Value ?? "", FileIMode = PKGNestedImageURootFile.Attribute("imode")?.Value ?? "", FileIndex = PKGNestedImageURootFile.Attribute("index")?.Value ?? "", FileINode = PKGNestedImageURootFile.Attribute("inode")?.Value ?? "", FileName = PKGNestedImageURootFile.Attribute("name")?.Value ?? "" };
                                        NestedImageURootFiles.Add(NewPS5PKGURootFile);
                                    }
                                }

                                // Get the directories in uroot
                                var PKGNestedImageURootDirectories = PKGConfigurationXML.Descendants("nested-image").FirstOrDefault()?.Descendants("root").FirstOrDefault()?.Descendants("dir").FirstOrDefault()?.Descendants("dir");
                                if (PKGNestedImageURootDirectories != null)
                                {
                                    foreach (XElement PKGNestedImageURootDirectory in PKGNestedImageURootDirectories)
                                    {
                                        PS5PKGRootDirectory NewPS5PKGRootDirectory = new() { DirectorySize = PKGNestedImageURootDirectory.Attribute("size")?.Value ?? "", DirectoryLinks = PKGNestedImageURootDirectory.Attribute("links")?.Value ?? "", DirectoryIMode = PKGNestedImageURootDirectory.Attribute("imode")?.Value ?? "", DirectoryIndex = PKGNestedImageURootDirectory.Attribute("index")?.Value ?? "", DirectoryINode = PKGNestedImageURootDirectory.Attribute("inode")?.Value ?? "", DirectoryName = PKGNestedImageURootDirectory.Attribute("name")?.Value ?? "" };
                                        NestedImageRootDirectories.Add(NewPS5PKGRootDirectory);
                                    }
                                }

                                // Extract param.json & icon0.png
                                using var NewFileStream = new FileStream(pkgPath, FileMode.Open, FileAccess.Read);
                                NewFileStream.Seek(0L, SeekOrigin.End);

                                long ContainerOffsetDecValue = 0L;
                                long EntryOffsetDecValue = 0L;
                                int EntrySizeDecValue = 0;

                                long ParamJSONOffsetPosition = 0L;
                                long Icon0OffsetPosition = 0L;
                                long Pic0OffsetPosition = 0L;
                                long Snd0OffsetPosition = 0;

                                long PKGFileLength = NewFileStream.Length;

                                var ParamJsonPKGEntry = new PS5PKGEntry();
                                var Icon0PKGEntry = new PS5PKGEntry();
                                var Pic0PKGEntry = new PS5PKGEntry();
                                var Snd0PKGEntry = new PS5PKGEntry();

                                // Get the param.json and icon0.png PKG entry info
                                foreach (XElement PKGEntry in PKGConfigurationXML.Descendants("entries").Descendants("entry"))
                                {
                                    if (PKGEntry != null)
                                    {
                                        if (PKGEntry.Attribute("name")?.Value == "param.json")
                                        {
                                            ParamJsonPKGEntry.EntryOffset = PKGEntry.Attribute("offset")?.Value ?? "";
                                            ParamJsonPKGEntry.EntrySize = PKGEntry.Attribute("size")?.Value ?? "";
                                            ParamJsonPKGEntry.EntryName = PKGEntry.Attribute("name")?.Value ?? "";
                                        }
                                        if (PKGEntry.Attribute("name")?.Value == "icon0.png")
                                        {
                                            Icon0PKGEntry.EntryOffset = PKGEntry.Attribute("offset")?.Value ?? "";
                                            Icon0PKGEntry.EntrySize = PKGEntry.Attribute("size")?.Value ?? "";
                                            Icon0PKGEntry.EntryName = PKGEntry.Attribute("name")?.Value ?? "";
                                        }
                                        if (PKGEntry.Attribute("name")?.Value == "pic0.png")
                                        {
                                            Pic0PKGEntry.EntryOffset = PKGEntry.Attribute("offset")?.Value ?? "";
                                            Pic0PKGEntry.EntrySize = PKGEntry.Attribute("size")?.Value ?? "";
                                            Pic0PKGEntry.EntryName = PKGEntry.Attribute("name")?.Value ?? "";
                                        }
                                        if (PKGEntry.Attribute("name")?.Value == "snd0.at9")
                                        {
                                            Snd0PKGEntry.EntryOffset = PKGEntry.Attribute("offset")?.Value ?? "";
                                            Snd0PKGEntry.EntrySize = PKGEntry.Attribute("size")?.Value ?? "";
                                            Snd0PKGEntry.EntryName = PKGEntry.Attribute("name")?.Value ?? "";
                                        }
                                    }
                                }

                                // PARAM.JSON
                                if (!string.IsNullOrEmpty(ParamJsonPKGEntry.EntryOffset) && !string.IsNullOrEmpty(ParamJsonPKGEntry.EntrySize))
                                {
                                    // Get decimal offset values
                                    if (!string.IsNullOrEmpty(PKGMountImageContainerOffset))
                                    {
                                        ContainerOffsetDecValue = Convert.ToInt64(PKGMountImageContainerOffset, 16);
                                    }
                                    if (!string.IsNullOrEmpty(ParamJsonPKGEntry.EntryOffset))
                                    {
                                        EntryOffsetDecValue = Convert.ToInt64(ParamJsonPKGEntry.EntryOffset, 16);
                                    }
                                    if (!string.IsNullOrEmpty(ParamJsonPKGEntry.EntrySize))
                                    {
                                        EntrySizeDecValue = Convert.ToInt32(ParamJsonPKGEntry.EntrySize, 16);
                                    }
                                    ParamJSONOffsetPosition = ContainerOffsetDecValue + EntryOffsetDecValue;

                                    // Seek to the beginning of the param.json file and read
                                    byte[] ParamFileBuffer = new byte[EntrySizeDecValue];
                                    NewFileStream.Seek(ParamJSONOffsetPosition, SeekOrigin.Begin);
                                    NewFileStream.ReadExactly(ParamFileBuffer);

                                    if (!string.IsNullOrWhiteSpace(Encoding.UTF8.GetString(ParamFileBuffer)))
                                    {
                                        CurrentParamJSON = Encoding.UTF8.GetString(ParamFileBuffer);
                                        var ParamData = JsonConvert.DeserializeObject<PS5Param>(Encoding.UTF8.GetString(ParamFileBuffer));
                                        var NewPS5Game = new PS5Game();

                                        if (ParamData != null)
                                        {
                                            ExportParamJSONButton.IsEnabled = true;

                                            if (ParamData.TitleId != null)
                                            {
                                                NewPS5Game.GameID = "Title ID: " + ParamData.TitleId;
                                                NewPS5Game.GameRegion = "Region: " + PS5Game.GetGameRegion(ParamData.TitleId, ParamData.ContentId ?? PS5PKG.GetContainerContentId(pkgPath));
                                CurrentVersionFileUri = (ParamData.VersionFileUri ?? "").Trim('\0', ' ', '\r', '\n', '\t');
                                            }

                                            bool NonENUSTitle = false;
                                            if (ParamData.LocalizedParameters!.EnUS is not null)
                                            {
                                                NewPS5Game.GameTitle = ParamData.LocalizedParameters.EnUS.TitleName;
                                            }
                                            else
                                            {
                                                NonENUSTitle = true;
                                            }
                                            if (ParamData.LocalizedParameters.DeDE is not null)
                                            {
                                                NewPS5Game.DEGameTitle = ParamData.LocalizedParameters.DeDE.TitleName;
                                            }
                                            if (ParamData.LocalizedParameters.FrFR is not null)
                                            {
                                                NewPS5Game.FRGameTitle = ParamData.LocalizedParameters.FrFR.TitleName;
                                            }
                                            if (ParamData.LocalizedParameters.ItIT is not null)
                                            {
                                                NewPS5Game.ITGameTitle = ParamData.LocalizedParameters.ItIT.TitleName;
                                            }
                                            if (ParamData.LocalizedParameters.EsES is not null)
                                            {
                                                NewPS5Game.ESGameTitle = ParamData.LocalizedParameters.EsES.TitleName;
                                            }
                                            if (ParamData.LocalizedParameters.JaJP is not null)
                                            {
                                                NewPS5Game.JPGameTitle = ParamData.LocalizedParameters.JaJP.TitleName;
                                            }
                                            if (NonENUSTitle)
                                            {
                                                NewPS5Game.GameTitle = GetAlternativeGameTitle(ParamData);
                                            }

                                            if (ParamData.ContentId != null)
                                            {
                                                NewPS5Game.GameContentID = "Content ID: " + ParamData.ContentId;
                                            }

                                            NewPS5Game.GameCategory = "Type: " + PS5PKG.GetPackageTypeText(ParamData.ApplicationCategoryType, PS5PKG.GetContainerInfo(pkgPath), PKGType == PS5PKG.PKGType.Meta, pkgPath);

                                            long PS5GameSize = PKGFileLength;
                                            NewPS5Game.GameSize = $"Size: {HumanReadableBytes(PS5GameSize)}";

                                            if (ParamData.ContentVersion != null)
                                            {
                                                NewPS5Game.GameVersion = "Version: " + ParamData.ContentVersion;
                                            }
                                            if (ParamData.RequiredSystemSoftwareVersion != null)
                                            {
                                                NewPS5Game.GameRequiredFirmware = "Required Firmware: " + ParamData.RequiredSystemSoftwareVersion.Replace("0x", "").Insert(2, ".").Insert(5, ".").Insert(8, ".").Remove(11, 8);
                                            }

                                            GameTitleTextBlock.IsVisible = true;
                                            GameIDTextBlock.IsVisible = true;
                                            GameRegionTextBlock.IsVisible = true;
                                            GameVersionTextBlock.IsVisible = true;
                                            GameContentIDTextBlock.IsVisible = true;
                                            GameCategoryTextBlock.IsVisible = true;
                                            GameSizeTextBlock.IsVisible = true;
                                            GameRequiredFirmwareTextBlock.IsVisible = true;

                                            GameTitleTextBlock.Text = NewPS5Game.GameTitle;
                                            GameIDTextBlock.Text = NewPS5Game.GameID;
                                            GameRegionTextBlock.Text = NewPS5Game.GameRegion;
                                            GameVersionTextBlock.Text = NewPS5Game.GameVersion;
                                            GameContentIDTextBlock.Text = NewPS5Game.GameContentID;
                                            GameCategoryTextBlock.Text = NewPS5Game.GameCategory;
                                            GameSizeTextBlock.Text = NewPS5Game.GameSize;
                                            GameRequiredFirmwareTextBlock.Text = NewPS5Game.GameRequiredFirmware;
                                        }
                                    }

                                }

                                // ICON0.PNG
                                if (!string.IsNullOrEmpty(Icon0PKGEntry.EntryOffset) && !string.IsNullOrEmpty(Icon0PKGEntry.EntrySize))
                                {

                                    // Get decimal offset values
                                    if (!string.IsNullOrEmpty(PKGMountImageContainerOffset))
                                    {
                                        ContainerOffsetDecValue = Convert.ToInt64(PKGMountImageContainerOffset, 16);
                                    }
                                    if (!string.IsNullOrEmpty(Icon0PKGEntry.EntryOffset))
                                    {
                                        EntryOffsetDecValue = Convert.ToInt64(Icon0PKGEntry.EntryOffset, 16);
                                    }
                                    if (!string.IsNullOrEmpty(Icon0PKGEntry.EntrySize))
                                    {
                                        EntrySizeDecValue = Convert.ToInt32(Icon0PKGEntry.EntrySize, 16);
                                    }
                                    Icon0OffsetPosition = ContainerOffsetDecValue + EntryOffsetDecValue;

                                    // Seek to the beginning of the icon0.png file and read
                                    byte[] Icon0FileBuffer = new byte[EntrySizeDecValue];
                                    NewFileStream.Seek(Icon0OffsetPosition, SeekOrigin.Begin);
                                    NewFileStream.ReadExactly(Icon0FileBuffer);

                                    // Check the buffer and display the icon
                                    if (Icon0FileBuffer != null)
                                    {
                                        AnyBitmap Icon0BitmapImage = AnyBitmap.FromBytes(Icon0FileBuffer);
                                        PKGIconImage.Source = AnyBitmapToIImage(Icon0BitmapImage);
                                        CurrentIcon0 = Icon0BitmapImage;
                                        ExportIcon0PNGButton.IsEnabled = true;
                                    }
                                }

                                // PIC0.PNG
                                if (!string.IsNullOrEmpty(Pic0PKGEntry.EntryOffset) && !string.IsNullOrEmpty(Pic0PKGEntry.EntrySize))
                                {

                                    // Get decimal offset values
                                    if (!string.IsNullOrEmpty(PKGMountImageContainerOffset))
                                    {
                                        ContainerOffsetDecValue = Convert.ToInt64(PKGMountImageContainerOffset, 16);
                                    }
                                    if (!string.IsNullOrEmpty(Pic0PKGEntry.EntryOffset))
                                    {
                                        EntryOffsetDecValue = Convert.ToInt64(Pic0PKGEntry.EntryOffset, 16);
                                    }
                                    if (!string.IsNullOrEmpty(Pic0PKGEntry.EntrySize))
                                    {
                                        EntrySizeDecValue = Convert.ToInt32(Pic0PKGEntry.EntrySize, 16);
                                    }
                                    Pic0OffsetPosition = ContainerOffsetDecValue + EntryOffsetDecValue;

                                    // Seek to the beginning of the icon0.png file and read
                                    byte[] Pic0FileBuffer = new byte[EntrySizeDecValue];
                                    NewFileStream.Seek(Pic0OffsetPosition, SeekOrigin.Begin);
                                    NewFileStream.ReadExactly(Pic0FileBuffer);

                                    // Check the buffer and display the icon
                                    if (Pic0FileBuffer != null)
                                    {
                                        AnyBitmap Pic0BitmapImage = AnyBitmap.FromBytes(Pic0FileBuffer);
                                        PKGIconImage.Source ??= AnyBitmapToIImage(Pic0BitmapImage); // only when there is no icon0
                                        CurrentPic0 = Pic0BitmapImage;
                                        ExportPic0Button.IsEnabled = true;
                                    }
                                }

                                // SND0.AT9
                                if (!string.IsNullOrEmpty(Snd0PKGEntry.EntryOffset) && !string.IsNullOrEmpty(Snd0PKGEntry.EntrySize))
                                {
                                    if (!string.IsNullOrEmpty(PKGMountImageContainerOffset))
                                    {
                                        ContainerOffsetDecValue = Convert.ToInt64(PKGMountImageContainerOffset, 16);
                                    }
                                    if (!string.IsNullOrEmpty(Snd0PKGEntry.EntryOffset))
                                    {
                                        EntryOffsetDecValue = Convert.ToInt64(Snd0PKGEntry.EntryOffset, 16);
                                    }
                                    if (!string.IsNullOrEmpty(Snd0PKGEntry.EntrySize))
                                    {
                                        EntrySizeDecValue = Convert.ToInt32(Snd0PKGEntry.EntrySize, 16);
                                    }
                                    Snd0OffsetPosition = ContainerOffsetDecValue + EntryOffsetDecValue;

                                    byte[] Snd0FileBuffer = new byte[EntrySizeDecValue];
                                    NewFileStream.Seek(Snd0OffsetPosition, SeekOrigin.Begin);
                                    NewFileStream.ReadExactly(Snd0FileBuffer);

                                    if (Snd0FileBuffer != null)
                                    {
                                        ExportSnd0Button.IsEnabled = true;
                                        CurrentSnd0 = Snd0FileBuffer;
                                    }
                                }

                                NewFileStream.Close();
                            }
                        }
                    }
                    else { return; }
                }
            }
        }

        private void ShowPKGPFSImageFilesButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentListViewTitleTextBlock.Text = "PKG PFS Image Files :";

            HideListBoxes();
            PKGImageFilesListBox.IsVisible = true;
            PKGImageFilesListBox.Items.Clear();

            if (PFSImageRootFiles != null && PFSImageRootFiles.Count > 0)
            {
                foreach (var PFSImageRootFile in PFSImageRootFiles)
                    PKGImageFilesListBox.Items.Add(PFSImageRootFile);
            }
        }

        private void ShowPKGPFSImageDirectoriesButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentListViewTitleTextBlock.Text = "PKG PFS Image Directories :";

            HideListBoxes();
            PKGImageDirectoriesListBox.IsVisible = true;
            PKGImageDirectoriesListBox.Items.Clear();

            if (PFSImageRootDirectories != null && PFSImageRootDirectories.Count > 0)
            {
                foreach (var PFSImageRootDirectory in PFSImageRootDirectories)
                    PKGImageDirectoriesListBox.Items.Add(PFSImageRootDirectory);
            }
        }

        private void ShowPKGNestedImageFilesButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentListViewTitleTextBlock.Text = "PKG Nested Image Files :";

            HideListBoxes();
            PKGImageFilesListBox.IsVisible = true;
            PKGImageFilesListBox.Items.Clear();

            if (NestedImageRootFiles != null && NestedImageRootFiles.Count > 0)
            {
                foreach (var NestedImageRootFile in NestedImageRootFiles)
                    PKGImageFilesListBox.Items.Add(NestedImageRootFile);
            }
        }

        private void ShowPKGNestedImageDirectoriesButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentListViewTitleTextBlock.Text = "PKG Nested Image Directories :";

            HideListBoxes();
            PKGImageDirectoriesListBox.IsVisible = true;
            PKGImageDirectoriesListBox.Items.Clear();

            if (NestedImageRootDirectories != null && NestedImageRootDirectories.Count > 0)
            {
                foreach (var NestedImageRootDirectory in NestedImageRootDirectories)
                    PKGImageDirectoriesListBox.Items.Add(NestedImageRootDirectory);
            }
        }

        private void ShowPKGScenariosButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentListViewTitleTextBlock.Text = "PKG Scenarios :";

            HideListBoxes();
            PKGScenariosListBox.IsVisible = true;
        }

        private void ShowPKGChunksButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentListViewTitleTextBlock.Text = "PKG Chunks :";

            HideListBoxes();
            PKGChunksListBox.IsVisible = true;
        }

        private void ShowPKGOutersButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentListViewTitleTextBlock.Text = "PKG Outers :";

            HideListBoxes();
            PKGOutersListBox.IsVisible = true;
        }

        private void ShowPKGEntriesButton_Click(object sender, RoutedEventArgs e)
        {
            CurrentListViewTitleTextBlock.Text = "PKG Entries :";

            HideListBoxes();
            PKGContentListBox.IsVisible = true;
        }

        private async void ExportConfigurationXMLButton_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentConfigurationXML != null)
            {
                if (HostWindow is not Window window)
                    return;

                var newSaveFileDialog = new SaveFileDialog() { Title = "Select a save path", InitialFileName = "configuration.xml", Filters = [new FileDialogFilter() { Name = "XML files", Extensions = { "xml" } }] };
                var selectedSaveFile = await newSaveFileDialog.ShowAsync(window);
                if (selectedSaveFile != null)
                {
                    CurrentConfigurationXML.Save(selectedSaveFile);
                }
            }
        }

        private async void ExportParamJSONButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(CurrentParamJSON))
            {
                if (HostWindow is not Window window)
                    return;

                var newSaveFileDialog = new SaveFileDialog() { Title = "Select a save path", InitialFileName = "param.json", Filters = [new FileDialogFilter() { Name = "JSON files", Extensions = { "json" } }] };
                var selectedSaveFile = await newSaveFileDialog.ShowAsync(window);
                if (selectedSaveFile != null)
                {
                    File.WriteAllText(selectedSaveFile, CurrentParamJSON);
                }
            }
        }

        private async void ExportIcon0PNGButton_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentIcon0 != null)
            {
                if (HostWindow is not Window window)
                    return;

                var newSaveFileDialog = new SaveFileDialog() { Title = "Select a save path", InitialFileName = "icon0.png", Filters = [new FileDialogFilter() { Name = "PNG files", Extensions = { "png" } }] };
                var selectedSaveFile = await newSaveFileDialog.ShowAsync(window);
                if (selectedSaveFile != null)
                {
                    CurrentIcon0.SaveAs(selectedSaveFile);
                }
            }
        }

        private async void ExportPic0Button_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentPic0 != null)
            {
                if (HostWindow is not Window window)
                    return;

                var newSaveFileDialog = new SaveFileDialog() { Title = "Select a save path", InitialFileName = "pic0.png", Filters = [new FileDialogFilter() { Name = "PNG files", Extensions = { "png" } }] };
                var selectedSaveFile = await newSaveFileDialog.ShowAsync(window);
                if (selectedSaveFile != null)
                {
                    CurrentPic0.SaveAs(selectedSaveFile);
                }
            }
        }

        private static string SafeRelPath(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var parts = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Where(x => x != "." && x != "..")
                .Select(x => new string(x.Select(c => invalid.Contains(c) ? '_' : c).ToArray()));
            return string.Join('/', parts);
        }

        private async void ExportAllEntriesButton_Click(object sender, RoutedEventArgs e) =>
            await ExportManyAsync(CurrentMetaEntries.ToList(), Entry => SafeRelPath(Entry.Name));

        // a folder from the list, saved with its own name and subfolders
        private async Task ExportFolderAsync(string folder)
        {
            int NameStart = folder.LastIndexOf('/') + 1;
            var Paths = new Dictionary<PS5PKG.MetaPKGEntry, string>();
            foreach (var (VPath, Entry) in MetaFiles)
                if (VPath.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                    Paths[Entry] = SafeRelPath(VPath[NameStart..]);
            await ExportManyAsync(Paths.Keys.ToList(), Entry => Paths[Entry]);
        }

        private async Task ExportManyAsync(List<PS5PKG.MetaPKGEntry> Entries, Func<PS5PKG.MetaPKGEntry, string> relativePath)
        {
            if (Extracting || Entries.Count == 0 || HostWindow is not Window window)
                return;

            // taken now, so switching packages during the export does not mix them
            string PkgPath = CurrentPKGPath;

            var newFolderDialog = new OpenFolderDialog() { Title = "Select an export folder" };
            var selectedFolder = await newFolderDialog.ShowAsync(window);
            if (string.IsNullOrEmpty(selectedFolder))
                return;

            var Readable = Entries.Where(i => i.Offset >= 0).ToList();
            long TotalBytes = Readable.Sum(i => (long)i.Size);
            if (!await HasRoomAsync(selectedFolder, TotalBytes) || Extracting)
                return;

            var (Progress, Finished) = StartProgress(Readable.Count, TotalBytes);
            try
            {
                var (Exported, Skipped) = await Task.Run(() => ExportAll(PkgPath, selectedFolder, Entries, relativePath, Progress));
                Finished();
                var doneBox = Popup("Export finished", Skipped == 0 ? $"Exported {Exported} entries." : $"Exported {Exported} entries. Skipped {Skipped}.", ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Success);
                await doneBox.ShowWindowAsync();
            }
            catch (OperationCanceledException)
            {
                Finished();
                await ShowCancelledAsync(Progress.Files, selectedFolder);
            }
            catch (Exception ex)
            {
                Finished();
                var FailedBox = Popup("Export failed", ex.Message, ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Error);
                await FailedBox.ShowWindowAsync();
            }
        }

        private static (int Exported, int Skipped) ExportAll(
            string pkgPath, string folder, List<PS5PKG.MetaPKGEntry> entries, Func<PS5PKG.MetaPKGEntry, string> relativePath, ExtractProgress progress)
        {
            var Used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int Exported = 0, Skipped = 0;
            var Inner = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var Entry in entries)
            {
                progress.Token.ThrowIfCancellationRequested();
                if (Entry.Offset < 0) { Skipped++; continue; }
                string Rel = relativePath(Entry);
                if (Rel.Length == 0) Rel = $"entry_{Entry.Id:X4}.bin";
                if (!Used.Add(Rel))
                {
                    string Dir = Path.GetDirectoryName(Rel) ?? "";
                    Rel = Path.Combine(Dir, $"{Path.GetFileNameWithoutExtension(Rel)}_{Entry.Id:X4}{Path.GetExtension(Rel)}").Replace('\\', '/');
                    Used.Add(Rel);
                }
                string FullPath = Path.Combine(folder, Rel);
                Directory.CreateDirectory(Path.GetDirectoryName(FullPath)!);
                try
                {
                    if (FpkgReader.IsInnerEntry(Entry))
                        Inner[Entry.Name] = FullPath; // written together below, so the package opens once
                    else
                    {
                        PS5PKG.ExtractMetaPKGEntry(pkgPath, Entry, FullPath);
                        Exported++;
                        progress.Add(Entry.Size);
                        progress.FileDone();
                    }
                }
                catch (Exception) { Skipped++; }
            }

            if (Inner.Count > 0)
            {
                int Total = Inner.Count;
                try
                {
                    int Failed = FpkgReader.Export(pkgPath, Inner, output => new ProgressStream(output, progress));
                    Exported += Total - Failed;
                    Skipped += Failed;
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { Skipped += Total; }
            }
            return (Exported, Skipped);
        }

        #region Drag & drop, menus and content viewer

        private void ExitMenuItem_Click(object sender, RoutedEventArgs e)
        {
            HostWindow?.Close();
        }

        private void NewTabMenuItem_Click(object? sender, RoutedEventArgs e) => Host?.NewTab();

        private void CloseTabMenuItem_Click(object? sender, RoutedEventArgs e) => Host?.CloseTab(this);

        private async void AboutMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var box = Popup("About", "PS5 Package Viewer\nImproved by TMGHD272\nBased on PS5PKGReader by SvenGDK\n\nDrop a .pkg onto the window to open it.", ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Info);
            await box.ShowWindowAsync();
        }

        public class MetaRow
        {
            public PS5PKG.MetaPKGEntry? Entry { get; set; }
            public string TypeText { get; set; } = "";
            public string Name { get; set; } = "";
            public string SizeText { get; set; } = "";
            public string SourceText { get; set; } = "";
            public string FolderPath { get; set; } = "";
            public bool IsFolder { get; set; }
        }

        // Container metadata that is not a "frontend" file; hidden unless "Show PKG internal entries" is enabled
        private static bool IsInternalEntry(uint id) => id is 0x0001 or 0x0010 or 0x0020 or 0x0080 or 0x0100 or 0x0200 or 0x040A or 0x040B or 0x040C or 0x040D;

        private static string ParentFolder(string folder)
        {
            int Slash = folder.LastIndexOf('/');
            return Slash < 0 ? "" : folder[..Slash];
        }

        private static string StripLabel(string? text)
        {
            text ??= "";
            int Index = text.IndexOf(": ");
            return Index >= 0 ? text[(Index + 2)..] : text;
        }

        private string GetRootTitle()
        {
            string Id = StripLabel(GameIDTextBlock.Text);
            return string.IsNullOrWhiteSpace(Id) ? Path.GetFileNameWithoutExtension(LoadedPKGPath) : Id;
        }

        private void BuildMetaFiles()
        {
            var Files = CurrentMetaEntries
                .Where(en => ShowInternalEntries || !IsInternalEntry(en.Id))
                .Select(en => (VPath: (IsInternalEntry(en.Id) ? "pkg_internal/" : "sce_sys/") + en.Name.Replace('\\', '/').TrimStart('/'), Entry: en))
                .ToList();

            Files.AddRange(NestedListing.Select(n => (VPath: n.Name, Entry: n)));

            if (ShowInternalEntries)
                Files.AddRange(RawRegions.Select(r => (VPath: "raw/" + r.Name, Entry: r)));

            MetaFiles = Files;
        }

        private void RebuildMetaTree()
        {
            MetaTreeNodes = [];
            MetaTreeView.Items.Clear();

            MetaRootNode = new TreeViewItem { Header = GetRootTitle(), Tag = "", IsExpanded = true };
            MetaTreeNodes[""] = MetaRootNode;

            var Folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var File in MetaFiles)
            {
                var Parts = File.VPath.Split('/');
                string Acc = "";
                for (int i = 0; i < Parts.Length - 1; i++)
                {
                    Acc = Acc.Length == 0 ? Parts[i] : Acc + "/" + Parts[i];
                    Folders.Add(Acc);
                }
            }

            foreach (var Folder in Folders)
            {
                string Parent = ParentFolder(Folder);
                string Header = Parent.Length == 0 ? Folder : Folder[(Parent.Length + 1)..];
                var Node = new TreeViewItem { Header = Header, Tag = Folder, IsExpanded = false };
                MetaTreeNodes[Folder] = Node;
                MetaTreeNodes[Parent].Items.Add(Node);
            }

            MetaTreeView.Items.Add(MetaRootNode);
        }

        private void SelectMetaFolder(string folder)
        {
            SuppressTreeEvents = true;
            if (MetaTreeNodes.TryGetValue(folder, out var Node))
            {
                // open the folders above it so the selection is visible
                for (var Above = Node.Parent as TreeViewItem; Above != null; Above = Above.Parent as TreeViewItem)
                    Above.IsExpanded = true;
                MetaTreeView.SelectedItem = Node;
            }
            SuppressTreeEvents = false;
            ShowFolder(folder);
        }

        private static string GetSourceText(PS5PKG.MetaPKGEntry entry) => FpkgReader.IsInnerEntry(entry) ? "Inner PFS image" : "PKG entry";

        private static string GetTypeText(PS5PKG.MetaPKGEntry entry)
        {
            string Ext = Path.GetExtension(entry.Name).TrimStart('.').ToUpperInvariant();
            if (Ext.Length == 0) Ext = "DATA";
            if (entry.Offset < 0) return $"{Ext} (listing only)";
            return entry.Info.Length > 0 ? $"{Ext} {entry.Info}" : Ext;
        }

        private void ShowFolder(string folder)
        {
            CurrentFolder = folder;
            PreviewVersion++;
            ClearMetaPreview();

            if (MetaFiles.Count == 0)
            {
                MetaFilesListBox.ItemsSource = null;
                StatusCounts = "";
                UpdateStatus();
                return;
            }

            var Rows = new List<MetaRow>();
            string Query = (MetaSearchTextBox.Text ?? "").Trim();

            if (Query.Length > 0)
            {
                foreach (var Match in MetaFiles.OrderBy(f => f.VPath, StringComparer.OrdinalIgnoreCase))
                {
                    string SizeText = HumanReadableBytes(Match.Entry.Size);
                    string TypeText = GetTypeText(Match.Entry);
                    if (Match.VPath.Contains(Query, StringComparison.OrdinalIgnoreCase) || SizeText.Contains(Query, StringComparison.OrdinalIgnoreCase) || TypeText.Contains(Query, StringComparison.OrdinalIgnoreCase) || GetSourceText(Match.Entry).Contains(Query, StringComparison.OrdinalIgnoreCase))
                        Rows.Add(new MetaRow { Entry = Match.Entry, Name = Match.VPath, SizeText = SizeText, TypeText = TypeText, SourceText = GetSourceText(Match.Entry) });
                }
                StatusCounts = $"{Rows.Count} match(es)";
            }
            else
            {
                if (folder.Length > 0)
                    Rows.Add(new MetaRow { Name = "..", TypeText = "Folder", FolderPath = ParentFolder(folder), IsFolder = true });

                string Prefix = folder.Length == 0 ? "" : folder + "/";
                var SubFolders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                var Files = new List<(string Name, PS5PKG.MetaPKGEntry Entry)>();

                foreach (var File in MetaFiles)
                {
                    if (!File.VPath.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string Rest = File.VPath[Prefix.Length..];
                    int Slash = Rest.IndexOf('/');
                    if (Slash >= 0) SubFolders.Add(Rest[..Slash]);
                    else Files.Add((Rest, File.Entry));
                }

                foreach (var Sub in SubFolders)
                    Rows.Add(new MetaRow { Name = Sub, TypeText = "Folder", FolderPath = Prefix + Sub, IsFolder = true });
                foreach (var File in Files.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                    Rows.Add(new MetaRow { Entry = File.Entry, Name = File.Name, SizeText = HumanReadableBytes(File.Entry.Size), TypeText = GetTypeText(File.Entry), SourceText = GetSourceText(File.Entry) });

                StatusCounts = $"{SubFolders.Count} folder(s) and {Files.Count} file(s)";
            }

            MetaFilesListBox.ItemsSource = Rows;
            StatusExtra = Extracting ? ExtractStatus : "";
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            var Parts = new List<string>();
            if (StatusFile.Length > 0) Parts.Add(StatusFile);
            if (CurrentPKGKind.Length > 0) Parts.Add(CurrentPKGKind);
            if (StatusCounts.Length > 0) Parts.Add(StatusCounts);
            if (StatusExtra.Length > 0) Parts.Add(StatusExtra);

            StatusTextBlock.Text = Parts.Count > 0 ? string.Join("  |  ", Parts) : "Select or drop a PS5 .pkg file";
        }

        private void RefreshChrome()
        {
            HeaderChanged?.Invoke(this);
            if (MetaRootNode != null)
                MetaRootNode.Header = GetRootTitle();
            UpdateStatus();
        }

        private void ShowMetaView()
        {
            ExportEntryButton.IsEnabled = true;
            ExportAllEntriesButton.IsEnabled = true;
            ViewContentsMenuItem.IsEnabled = true;
            ViewContentsMenuItem.IsChecked = true;

            // icon for the info panel (the retail loader may replace it later)
            var IconEntry = CurrentMetaEntries.FirstOrDefault(en => en.Id == 0x1200) ?? CurrentMetaEntries.FirstOrDefault(en => en.Name.Equals("icon0.png", StringComparison.OrdinalIgnoreCase));
            if (IconEntry != null)
            {
                try { PKGIconImage.Source = new Bitmap(new MemoryStream(PS5PKG.ReadMetaPKGEntry(CurrentPKGPath, IconEntry))); }
                catch { }
            }

            try { RawRegions = PS5PKG.GetRawRegions(CurrentPKGPath); }
            catch { RawRegions = []; }

            StatusFile = $"{Path.GetFileName(CurrentPKGPath)}  |  {HumanReadableBytes(new FileInfo(CurrentPKGPath).Length)}  |  {CurrentMetaEntries.Count} entries";

            BuildMetaFiles();
            RebuildMetaTree();
            PopulateExportMenu();

            HideListBoxes();
            CurrentListViewTitleTextBlock.IsVisible = false;
            MetaViewGrid.IsVisible = true;
            SelectMetaFolder("");
        }

        private void PopulateExportMenu()
        {
            ExportFilesMenuItem.Items.Clear();

            var AllItem = new MenuItem { Header = "All" };
            AllItem.Click += ExportAllEntriesButton_Click;
            ExportFilesMenuItem.Items.Add(AllItem);

            // inner files are left out: a game has hundreds, too many for a menu
            foreach (var File in MetaFiles.Where(f => f.Entry.Offset >= 0 && !FpkgReader.IsInnerEntry(f.Entry)))
            {
                // "_" would be read as an access key in a menu header
                var FileItem = new MenuItem { Header = File.Entry.Name.Replace("_", "__"), Tag = File.Entry };
                FileItem.Click += ExportMenuEntry_Click;
                ExportFilesMenuItem.Items.Add(FileItem);
            }

            ExportFilesMenuItem.IsEnabled = true;
        }

        private void ClearMetaPreview()
        {
            var OldImage = MetaPreviewImage.Source as IDisposable;
            MetaPreviewImage.Source = null;
            PreviewedImage = null;
            MetaPreviewTextBox.Text = "";
            MetaPreviewTextBox.IsVisible = false;
            MetaPreviewInfoTextBlock.Text = "";
            StopAudio();
            OldImage?.Dispose();
        }

        private void MetaTreeView_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (SuppressTreeEvents)
                return;
            if (MetaTreeView.SelectedItem is TreeViewItem { Tag: string FolderPath })
                ShowFolder(FolderPath);
        }

        private void MetaSearchTextBox_TextChanged(object? sender, TextChangedEventArgs e)
        {
            ShowFolder(CurrentFolder);
        }

        private static readonly HashSet<string> TextPreviewExtensions = new(StringComparer.OrdinalIgnoreCase) { ".json", ".xml", ".txt", ".ini", ".cfg", ".log", ".csv", ".yml", ".yaml", ".html", ".htm", ".md" };

        // First 256 KB of a text entry, decoded as UTF-8
        private static string ReadTextPreview(string pkgPath, PS5PKG.MetaPKGEntry entry)
        {
            const int MaxBytes = 256 * 1024;
            var Data = PS5PKG.ReadMetaPKGEntry(pkgPath, entry);
            int Length = Math.Min(Data.Length, MaxBytes);
            string Text = Encoding.UTF8.GetString(Data, 0, Length).TrimStart('\uFEFF').TrimEnd('\0');
            return Data.Length > MaxBytes ? Text + $"\n\n... preview truncated ({HumanReadableBytes(Data.Length)} in total, export it to see everything)" : Text;
        }

        private async void MetaFilesListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            int Version = ++PreviewVersion;
            ClearMetaPreview();

            if (MetaFilesListBox.SelectedItem is not MetaRow { Entry: not null } Row)
                return;

            var Entry = Row.Entry;
            string Ext = Path.GetExtension(Entry.Name).ToLowerInvariant();
            if (Entry.Offset < 0)
            {
                MetaPreviewInfoTextBlock.Text = $"{Path.GetFileName(Entry.Name)}\n{GetTypeText(Entry)}\nSize: {HumanReadableBytes(Entry.Size)} ({Entry.Size} bytes)\n\nListing only: this file cannot be previewed or exported.";
                return;
            }

            if (FpkgReader.IsInnerEntry(Entry))
            {
                string InnerDetails = $"{Path.GetFileName(Entry.Name)}\n{GetTypeText(Entry)}\nSize: {HumanReadableBytes(Entry.Size)} ({Entry.Size} bytes)\n\nThis file can be exported.";
                MetaPreviewInfoTextBlock.Text = InnerDetails;
                if (IsPreviewImage(Ext, Entry.Size))
                    await LoadImageAsync(Entry, Ext, InnerDetails, Version);
                return;
            }

            string Details = $"{Path.GetFileName(Entry.Name)}\n{GetTypeText(Entry)}\nSize: {HumanReadableBytes(Entry.Size)} ({Entry.Size} bytes)\nOffset: 0x{Entry.Offset:X}\nEntry ID: 0x{Entry.Id:X4}";
            MetaPreviewInfoTextBlock.Text = Details;

            if (IsPreviewImage(Ext, Entry.Size))
            {
                await LoadImageAsync(Entry, Ext, Details, Version);
            }
            else if ((Ext == ".at9" || Ext == ".wav") && Entry.Size < 200L * 1024 * 1024)
            {
                await LoadAudioAsync(Entry, Version);
            }
            else if (TextPreviewExtensions.Contains(Ext) && Entry.Size <= 4L * 1024 * 1024)
            {
                try
                {
                    var PreviewText = await Task.Run(() => ReadTextPreview(CurrentPKGPath, Entry));
                    if (Version != PreviewVersion)
                        return;
                    MetaPreviewTextBox.Text = PreviewText;
                    MetaPreviewTextBox.IsVisible = true;
                }
                catch
                {
                    if (Version == PreviewVersion)
                        MetaPreviewInfoTextBlock.Text = Details + "\nPreview failed.";
                }
            }
            else
            {
                MetaPreviewInfoTextBlock.Text = Details + "\nNo preview available.";
            }
        }

        private (string PkgPath, PS5PKG.MetaPKGEntry Entry)? PreviewedImage;
        private bool OpeningImage;

        private async void MetaPreviewImage_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (OpeningImage || PreviewedImage is not { } Shown || HostWindow is not Window Owner)
                return;
            var (PkgPath, Entry) = Shown;

            OpeningImage = true;
            try
            {
                bool Dds = Path.GetExtension(Entry.Name).Equals(".dds", StringComparison.OrdinalIgnoreCase);
                using var Full = await Task.Run(() =>
                {
                    var Data = ReadImageData(PkgPath, Entry);
                    return Dds ? DecodeDds(Data, int.MaxValue) : new Bitmap(new MemoryStream(Data));
                });

                // as large as the image, but no larger than the screen
                var Screen = Owner.Screens.ScreenFromVisual(Owner);
                double Scaling = Screen?.Scaling ?? 1;
                double Width = Full.PixelSize.Width / Scaling, Height = Full.PixelSize.Height / Scaling;
                double Fit = Screen == null ? 1 : Math.Min(1, Math.Min(Screen.WorkingArea.Width * 0.9 / Scaling / Width, Screen.WorkingArea.Height * 0.85 / Scaling / Height));

                var Viewer = new Window
                {
                    Title = Path.GetFileName(Entry.Name),
                    Width = Math.Max(320, Width * Fit),
                    Height = Math.Max(240, Height * Fit),
                    Background = Brushes.Black,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Content = new Image { Source = Full, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }
                };
                Viewer.KeyDown += (s, args) =>
                {
                    if (args.Key == Key.Escape)
                        Viewer.Close();
                };
                await Viewer.ShowDialog(Owner);
            }
            catch (Exception ex)
            {
                var FailedBox = Popup("Can't open this image", ex.Message, ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Error);
                await FailedBox.ShowWindowAsync();
            }
            finally
            {
                OpeningImage = false;
            }
        }

        private static bool IsPreviewImage(string ext, long size) =>
            (ext == ".png" && size < 64L * 1024 * 1024) || (ext == ".dds" && size < 128L * 1024 * 1024);

        private async Task LoadImageAsync(PS5PKG.MetaPKGEntry entry, string ext, string details, int version)
        {
            string PkgPath = CurrentPKGPath;
            try
            {
                var Preview = await Task.Run(() =>
                {
                    var Data = ReadImageData(PkgPath, entry);
                    return ext == ".dds" ? DecodeDds(Data) : Bitmap.DecodeToWidth(new MemoryStream(Data), 700);
                });
                if (version != PreviewVersion)
                {
                    Preview.Dispose();
                    return;
                }
                MetaPreviewImage.Source = Preview;
                PreviewedImage = (PkgPath, entry);
            }
            catch
            {
                if (version == PreviewVersion)
                    MetaPreviewInfoTextBlock.Text = details + "\nPreview failed.";
            }
        }

        private static byte[] ReadImageData(string pkgPath, PS5PKG.MetaPKGEntry entry)
        {
            if (!FpkgReader.IsInnerEntry(entry))
                return PS5PKG.ReadMetaPKGEntry(pkgPath, entry);

            // inner files can only be read by exporting them
            string TempFile = Path.Combine(Path.GetTempPath(), $"ps5pkgviewer_{Guid.NewGuid():N}.tmp");
            try
            {
                if (FpkgReader.Export(pkgPath, new Dictionary<string, string> { [entry.Name] = TempFile }) != 0)
                    throw new IOException("The file could not be read.");
                return File.ReadAllBytes(TempFile);
            }
            finally
            {
                try { File.Delete(TempFile); } catch (IOException) { }
            }
        }

        private static Bitmap DecodeDds(byte[] file, int maxWidth = 700)
        {
            if (file.Length < 128 || file[0] != 'D' || file[1] != 'D' || file[2] != 'S' || file[3] != ' ')
                throw new InvalidDataException("Not a DDS file.");
            long HeaderHeight = BitConverter.ToUInt32(file, 12), HeaderWidth = BitConverter.ToUInt32(file, 16);
            if (HeaderWidth == 0 || HeaderHeight == 0 || HeaderWidth > 16384 || HeaderHeight > 16384 || HeaderWidth * HeaderHeight > 8192L * 8192)
                throw new InvalidDataException("Unsupported texture size.");

            using var Source = new MemoryStream(file, writable: false);
            using var Texture = Pfim.Pfimage.FromStream(Source);
            if (Texture.Compressed)
                Texture.Decompress();

            var Pixels = DdsToBgra(Texture);
            var Handle = System.Runtime.InteropServices.GCHandle.Alloc(Pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var Full = new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Unpremul,
                    Handle.AddrOfPinnedObject(), new Avalonia.PixelSize(Texture.Width, Texture.Height), new Avalonia.Vector(96, 96), Texture.Width * 4);
                if (Texture.Width <= maxWidth)
                    return Full;
                using (Full)
                    return Full.CreateScaledBitmap(new Avalonia.PixelSize(maxWidth, Math.Max(1, Texture.Height * maxWidth / Texture.Width)));
            }
            finally
            {
                Handle.Free();
            }
        }

        private static byte[] DdsToBgra(Pfim.IImage image)
        {
            int Width = image.Width, Height = image.Height;
            var Source = image.Data;
            var Pixels = new byte[Width * Height * 4];

            for (int y = 0; y < Height; y++)
            {
                int Row = y * image.Stride;
                for (int x = 0; x < Width; x++)
                {
                    byte b, g, r, a = 255;
                    switch (image.Format)
                    {
                        case Pfim.ImageFormat.Rgba32:
                            int p = Row + x * 4;
                            b = Source[p]; g = Source[p + 1]; r = Source[p + 2]; a = Source[p + 3];
                            break;
                        case Pfim.ImageFormat.Rgb24:
                            int q = Row + x * 3;
                            b = Source[q]; g = Source[q + 1]; r = Source[q + 2];
                            break;
                        case Pfim.ImageFormat.Rgb8:
                            b = g = r = Source[Row + x];
                            break;
                        case Pfim.ImageFormat.R5g6b5:
                        case Pfim.ImageFormat.R5g5b5:
                        case Pfim.ImageFormat.R5g5b5a1:
                        case Pfim.ImageFormat.Rgba16:
                            int v = Source[Row + x * 2] | Source[Row + x * 2 + 1] << 8;
                            if (image.Format == Pfim.ImageFormat.R5g6b5)
                            {
                                b = (byte)((v & 31) * 255 / 31); g = (byte)((v >> 5 & 63) * 255 / 63); r = (byte)((v >> 11) * 255 / 31);
                            }
                            else if (image.Format == Pfim.ImageFormat.Rgba16)
                            {
                                b = (byte)((v & 15) * 17); g = (byte)((v >> 4 & 15) * 17); r = (byte)((v >> 8 & 15) * 17); a = (byte)((v >> 12) * 17);
                            }
                            else
                            {
                                b = (byte)((v & 31) * 255 / 31); g = (byte)((v >> 5 & 31) * 255 / 31); r = (byte)((v >> 10 & 31) * 255 / 31);
                                if (image.Format == Pfim.ImageFormat.R5g5b5a1) a = (byte)((v >> 15) * 255);
                            }
                            break;
                        default:
                            throw new InvalidDataException("Unsupported DDS format.");
                    }
                    int o = (y * Width + x) * 4;
                    Pixels[o] = b; Pixels[o + 1] = g; Pixels[o + 2] = r; Pixels[o + 3] = a;
                }
            }

            return Pixels;
        }

        private async void MetaFilesListBox_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (MetaFilesListBox.SelectedItem is not MetaRow Row)
                return;

            if (Row.IsFolder)
            {
                if (MetaTreeNodes.TryGetValue(Row.FolderPath, out var Node))
                    MetaTreeView.SelectedItem = Node;
                return;
            }

            if (Row.Entry != null)
                await ExportEntryAsync(Row.Entry);
        }

        private void ShowContentsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentMetaEntries.Count == 0)
                return;
            HideListBoxes();
            CurrentListViewTitleTextBlock.IsVisible = false;
            MetaViewGrid.IsVisible = true;
        }

        private bool Extracting = false;

        private void ToolsMenu_SubmenuOpened(object? sender, RoutedEventArgs e)
        {
            // shared by all tabs, so refresh each time the menu opens
            ReadEncryptedMenuItem.IsChecked = FpkgReader.ReadEncrypted;
            TrophiesMenuItem.IsEnabled = FindTrophyFile() != null;
        }

        private PS5PKG.MetaPKGEntry? FindTrophyFile() => MetaFiles
            .Where(f => f.Entry.Offset >= 0 && f.VPath.EndsWith(".ucp", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(f.VPath).StartsWith("trophy", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.VPath, StringComparer.OrdinalIgnoreCase)
            .Select(f => f.Entry)
            .FirstOrDefault();

        private async void TrophiesMenuItem_Click(object? sender, RoutedEventArgs e)
        {
            if (FindTrophyFile() is not { } Entry || HostWindow is not Window Owner)
                return;

            string PkgPath = CurrentPKGPath;
            var Icons = new List<Bitmap>();
            try
            {
                var Set = await Task.Run(() => TrophyFile.Read(ReadImageData(PkgPath, Entry)));

                static SolidColorBrush Paint(string hex) => new(Avalonia.Media.Color.Parse(hex));
                static IBrush GradeColor(string grade) => Paint(grade switch
                {
                    "Platinum" => "#8FB7FF",
                    "Gold" => "#E5B94E",
                    "Silver" => "#C4C9D1",
                    _ => "#C98A5B"
                });
                static StackPanel GradeMark(string grade, string label)
                {
                    var Mark = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                    Mark.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new Avalonia.CornerRadius(5), Background = GradeColor(grade), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                    Mark.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                    return Mark;
                }

                var Rows = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(16, 4, 16, 16) };
                var HiddenSwitches = new List<Action<bool>>();
                foreach (var Trophy in Set.Trophies)
                {
                    var Picture = new Image { Stretch = Stretch.Uniform };
                    if (Trophy.Icon != null)
                    {
                        var Icon = Bitmap.DecodeToWidth(new MemoryStream(Trophy.Icon), 128);
                        Icons.Add(Icon);
                        Picture.Source = Icon;
                    }
                    var Unknown = new TextBlock { Text = "?", FontSize = 28, Opacity = 0.5, IsVisible = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                    var IconArea = new Grid();
                    IconArea.Children.Add(Picture);
                    IconArea.Children.Add(Unknown);
                    var IconBox = new Border { Width = 64, Height = 64, CornerRadius = new Avalonia.CornerRadius(6), ClipToBounds = true, Background = Paint("#33808080"), Child = IconArea };

                    var NameText = new TextBlock { Text = Trophy.Name, FontSize = 15, FontWeight = Avalonia.Media.FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
                    var DetailText = new TextBlock { Text = Trophy.Detail, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
                    var Texts = new StackPanel { Spacing = 4, Margin = new Avalonia.Thickness(14, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                    Texts.Children.Add(NameText);
                    Texts.Children.Add(DetailText);

                    var Mark = GradeMark(Trophy.Grade, Trophy.Grade);
                    Mark.MinWidth = 78;

                    var Row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                    Grid.SetColumn(Texts, 1);
                    Grid.SetColumn(Mark, 2);
                    Row.Children.Add(IconBox);
                    Row.Children.Add(Texts);
                    Row.Children.Add(Mark);
                    var Card = new Border { Padding = new Avalonia.Thickness(10), CornerRadius = new Avalonia.CornerRadius(8), Background = Paint("#1C808080"), Child = Row };
                    Rows.Children.Add(Card);

                    if (Trophy.Hidden)
                    {
                        // covered until asked for, to avoid spoilers; click a card to show just that one
                        bool Shown = false;
                        void Reveal(bool show)
                        {
                            Shown = show;
                            NameText.Text = show ? Trophy.Name : "Hidden trophy";
                            DetailText.Text = show ? Trophy.Detail : "Click to reveal";
                            Picture.IsVisible = show;
                            Unknown.IsVisible = !show;
                        }
                        Reveal(false);
                        HiddenSwitches.Add(Reveal);
                        Card.Cursor = new Cursor(StandardCursorType.Hand);
                        Card.Tapped += (s, args) => Reveal(!Shown);
                    }
                }

                var Totals = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 16 };
                Totals.Children.Add(new TextBlock { Text = $"{Set.Trophies.Count} trophies", FontSize = 16, FontWeight = Avalonia.Media.FontWeight.Bold, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                foreach (var Grade in new[] { "Platinum", "Gold", "Silver", "Bronze" })
                {
                    int Count = Set.Trophies.Count(t => t.Grade == Grade);
                    if (Count > 0)
                        Totals.Children.Add(GradeMark(Grade, $"{Count} {Grade}"));
                }

                var Header = new StackPanel { Spacing = 6, Margin = new Avalonia.Thickness(16, 14, 16, 8) };
                Header.Children.Add(Totals);
                if (HiddenSwitches.Count > 0)
                {
                    var ShowHidden = new CheckBox { Content = $"Show all hidden trophies ({HiddenSwitches.Count})" };
                    ShowHidden.IsCheckedChanged += (s, args) =>
                    {
                        foreach (var Reveal in HiddenSwitches)
                            Reveal(ShowHidden.IsChecked == true);
                    };
                    Header.Children.Add(ShowHidden);
                }

                var Layout = new DockPanel();
                DockPanel.SetDock(Header, Dock.Top);
                Layout.Children.Add(Header);
                Layout.Children.Add(new ScrollViewer { Content = Rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });

                var Viewer = new Window
                {
                    Title = Set.Title.Length > 0 ? $"Trophies - {Set.Title}" : "Trophies",
                    Width = 620,
                    Height = 640,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Content = Layout
                };
                Viewer.KeyDown += (s, args) =>
                {
                    if (args.Key == Key.Escape)
                        Viewer.Close();
                };
                await Viewer.ShowDialog(Owner);
            }
            catch (Exception ex)
            {
                await Popup("Can't open trophies", ex.Message, ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Error).ShowWindowAsync();
            }
            finally
            {
                foreach (var Icon in Icons)
                    Icon.Dispose();
            }
        }

        private void ReadEncryptedMenuItem_Click(object? sender, RoutedEventArgs e)
        {
            FpkgReader.ReadEncrypted = ReadEncryptedMenuItem.IsChecked;
            if (PKGLoaded)
                LoadPKGFile(LoadedPKGPath);
        }

        private async void PasscodesMenuItem_Click(object? sender, RoutedEventArgs e)
        {
            if (HostWindow is not Window window)
                return;

            var Codes = FpkgReader.LoadPasscodes();
            bool Changed = false;
            var Mono = new Avalonia.Media.FontFamily("Cascadia Mono, Consolas, Menlo, monospace");

            var Input = new TextBox { Watermark = "32-character passcode", FontFamily = Mono, MaxLength = 32 };
            var AddButton = new Button { Content = "Add", IsDefault = true, IsEnabled = false, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
            var Status = new TextBlock { Text = "0 / 32", FontSize = 12, Opacity = 0.6 };
            var SavedList = new ListBox { Height = 150, FontFamily = Mono, BorderThickness = new Avalonia.Thickness(1), BorderBrush = Avalonia.Media.Brushes.Gray, ItemsSource = Codes.ToList() };
            var RemoveButton = new Button { Content = "Remove", IsEnabled = false };
            var OpenFileButton = new Button { Content = "Open file" };
            var CloseButton = new Button { Content = "Close", IsCancel = true, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };

            var AddRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            Grid.SetColumn(AddButton, 1);
            AddRow.Children.Add(Input);
            AddRow.Children.Add(AddButton);

            var BottomRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 8 };
            Grid.SetColumn(OpenFileButton, 1);
            Grid.SetColumn(CloseButton, 2);
            BottomRow.Children.Add(RemoveButton);
            BottomRow.Children.Add(OpenFileButton);
            BottomRow.Children.Add(CloseButton);

            var Panel = new StackPanel { Margin = new Avalonia.Thickness(16), Spacing = 8 };
            Panel.Children.Add(AddRow);
            Panel.Children.Add(Status);
            Panel.Children.Add(SavedList);
            Panel.Children.Add(BottomRow);
            Panel.Children.Add(new TextBlock { Text = "Common passcodes are tried automatically.", FontSize = 12, Opacity = 0.6, TextWrapping = Avalonia.Media.TextWrapping.Wrap });

            var Dialog = new Window { Title = "Passcodes", Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, CanMinimize = false, CanMaximize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = Panel };

            void Save(List<string> Updated)
            {
                try
                {
                    FpkgReader.SavePasscodes(Updated);
                    Codes = Updated;
                    Changed = true;
                    SavedList.ItemsSource = Codes.ToList();
                }
                catch (Exception ex) { Status.Text = ex.Message; }
            }

            Input.TextChanged += (_, _) =>
            {
                int Length = (Input.Text ?? "").Trim().Length;
                AddButton.IsEnabled = Length == 32;
                Status.Text = $"{Length} / 32";
            };
            AddButton.Click += (_, _) =>
            {
                string Code = (Input.Text ?? "").Trim();
                if (Code.Length != 32)
                    return;
                if (Codes.Contains(Code))
                {
                    Status.Text = "Already in the list.";
                    return;
                }
                Save(Codes.Append(Code).ToList());
                if (Codes.Contains(Code))
                    Input.Text = "";
            };
            SavedList.SelectionChanged += (_, _) => RemoveButton.IsEnabled = SavedList.SelectedItem != null;
            RemoveButton.Click += (_, _) =>
            {
                if (SavedList.SelectedItem is string Selected)
                    Save(Codes.Where(c => c != Selected).ToList());
            };
            OpenFileButton.Click += (_, _) =>
            {
                try
                {
                    if (!File.Exists(FpkgReader.PasscodesFile))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(FpkgReader.PasscodesFile)!);
                        File.WriteAllText(FpkgReader.PasscodesFile, "");
                    }
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FpkgReader.PasscodesFile) { UseShellExecute = true });
                }
                catch (Exception ex) { Status.Text = ex.Message; }
            };
            // picks up edits saved in the text viewer
            Dialog.Activated += (_, _) =>
            {
                var Current = FpkgReader.LoadPasscodes();
                if (Current.SequenceEqual(Codes))
                    return;
                Codes = Current;
                Changed = true;
                SavedList.ItemsSource = Codes.ToList();
            };
            CloseButton.Click += (_, _) => Dialog.Close();
            Dialog.Opened += (_, _) => Input.Focus();

            await Dialog.ShowDialog(window);

            if (Changed && PKGLoaded)
                LoadPKGFile(LoadedPKGPath);
        }

        private async void RemoveAppDataMenuItem_Click(object? sender, RoutedEventArgs e)
        {
            if (HostWindow is not Window window)
                return;

            var ConfirmBox = Popup("Remove all app data", "This deletes saved passcodes, settings, recent files and logs, then closes the app. This cannot be undone.\n\nPackages and extracted files are not touched.\n\nContinue?", ButtonEnum.YesNo, MsBox.Avalonia.Enums.Icon.Warning);
            if (await ConfirmBox.ShowWindowDialogAsync(window) != ButtonResult.Yes)
                return;

            var Problems = RemoveAppData();
            if (Problems.Count > 0)
            {
                var FailedBox = Popup("Some data was not removed", string.Join("\n", Problems), ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Warning);
                await FailedBox.ShowWindowDialogAsync(window);
            }
            window.Close();
        }

        // only the folders and files this app creates
        private static List<string> RemoveAppData()
        {
            var Problems = new List<string>();
            void Attempt(Action Delete)
            {
                try { Delete(); }
                catch (Exception ex) { Problems.Add(ex.Message); }
            }

            foreach (var Folder in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PS5PKGReader"),
                Path.Combine(AppContext.BaseDirectory, "fpkg-logs")
            })
            {
                if (Directory.Exists(Folder))
                    Attempt(() => Directory.Delete(Folder, true));
            }

            Attempt(() => File.Delete(Path.Combine(AppContext.BaseDirectory, "fpkg-error.txt")));
            // audio previews
            Attempt(() =>
            {
                foreach (var TempFile in Directory.GetFiles(Path.GetTempPath(), "ps5pkgviewer_*.wav"))
                    Attempt(() => File.Delete(TempFile));
            });
            return Problems;
        }

        private async void ExtractContentsMenuItem_Click(object? sender, RoutedEventArgs e)
        {
            if (Extracting || HostWindow is not Window window)
                return;

            if (CurrentMetaEntries.Count == 0)
            {
                var EmptyBox = Popup("Nothing to extract", "Open a package first.", ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Info);
                await EmptyBox.ShowWindowAsync();
                return;
            }

            // taken now, so switching packages during the extraction does not mix them
            string PkgPath = CurrentPKGPath;
            var Entries = CurrentMetaEntries.ToList();
            var Inner = NestedListing.Where(FpkgReader.IsInnerEntry).ToList();
            bool Fake = CurrentPKGKind == "Fake";

            var newFolderDialog = new OpenFolderDialog() { Title = "Select where to extract" };
            var selectedFolder = await newFolderDialog.ShowAsync(window);
            if (string.IsNullOrEmpty(selectedFolder))
                return;

            string Target = Path.Combine(selectedFolder, Path.GetFileNameWithoutExtension(PkgPath));

            if (Fake && !Inner.Any(i => i.Offset >= 0))
            {
                try { Inner = await Task.Run(() => FpkgReader.ListFiles(PkgPath)); }
                catch (Exception) { } // reported by the extraction below
            }

            var Readable = Inner.Where(i => i.Offset >= 0).ToList();
            long TotalBytes = ContentSize(Entries.Where(i => i.Offset >= 0), Readable);
            int TotalFiles = Readable.Count + OuterFiles(Entries, Readable).Count;
            if (!await HasRoomAsync(selectedFolder, TotalBytes) || Extracting)
                return;

            var (Progress, Finished) = StartProgress(TotalFiles, TotalBytes);

            try
            {
                var Result = await Task.Run(() => ExtractContents(PkgPath, Target, Entries, Inner, Fake, Progress));
                Finished();
                string Message = $"Extracted {Result.Written} files to:\n{Target}";
                if (Result.Problems.Count > 0)
                    Message += $"\n\n{Result.Problems.Count} problem(s), listed in extract-errors.txt.";
                var DoneBox = Popup("Extraction finished", Message, ButtonEnum.Ok, Result.Problems.Count == 0 ? MsBox.Avalonia.Enums.Icon.Success : MsBox.Avalonia.Enums.Icon.Warning);
                await DoneBox.ShowWindowAsync();
            }
            catch (OperationCanceledException)
            {
                Finished();
                await ShowCancelledAsync(Progress.Files, Target);
            }
            catch (Exception ex)
            {
                Finished();
                var FailedBox = Popup("Extraction failed", ex.Message, ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Error);
                await FailedBox.ShowWindowAsync();
            }
        }

        // the package's own entries that are extracted next to the game files, with where each one goes
        private static List<(PS5PKG.MetaPKGEntry Entry, string Rel)> OuterFiles(
            IEnumerable<PS5PKG.MetaPKGEntry> entries, IEnumerable<PS5PKG.MetaPKGEntry> inner)
        {
            var Used = new HashSet<string>(inner.Where(i => i.Offset >= 0).Select(i => SafeRelPath(i.Name)), StringComparer.OrdinalIgnoreCase);
            var Files = new List<(PS5PKG.MetaPKGEntry, string)>();
            foreach (var Entry in entries)
            {
                if (Entry.Offset < 0 || IsInternalEntry(Entry.Id) || FpkgReader.IsInnerEntry(Entry))
                    continue;
                string Rel = SafeRelPath(Entry.Name);
                if (Rel.Length == 0) Rel = $"entry_{Entry.Id:X4}.bin";
                if (!Rel.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase) && !Rel.StartsWith("sce_sys\\", StringComparison.OrdinalIgnoreCase))
                    Rel = Path.Combine("sce_sys", Rel);
                Rel = Rel.Replace('\\', '/');
                if (Used.Add(Rel))
                    Files.Add((Entry, Rel));
            }
            return Files;
        }

        private static long ContentSize(IEnumerable<PS5PKG.MetaPKGEntry> entries, IReadOnlyCollection<PS5PKG.MetaPKGEntry> inner) =>
            inner.Sum(i => (long)i.Size) + OuterFiles(entries, inner).Sum(f => (long)f.Entry.Size);

        // every popup, wide enough that its title and text are not cut off
        private static MsBox.Avalonia.Base.IMsBox<ButtonResult> Popup(string title, string message, ButtonEnum buttons, MsBox.Avalonia.Enums.Icon icon) =>
            MessageBoxManager.GetMessageBoxStandard(new MsBox.Avalonia.Dto.MessageBoxStandardParams
            {
                ContentTitle = title,
                ContentMessage = message,
                ButtonDefinitions = buttons,
                Icon = icon,
                MinWidth = 420,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            });

        private async Task<bool> HasRoomAsync(string folder, long needed)
        {
            long? Free = null;
            try { Free = new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
            catch (Exception) { } // network paths have no drive information
            if (Free is not long Available || Available >= needed)
                return true;

            var SpaceBox = Popup("Not enough space",
                $"Needed: {HumanReadableBytes(needed)}\nFree: {HumanReadableBytes(Available)}", ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Warning);
            await SpaceBox.ShowWindowAsync();
            return false;
        }

        // Shows the count and Cancel button in the status bar until Finished is called.
        private (ExtractProgress Progress, Action Finished) StartProgress(int totalFiles, long totalBytes)
        {
            var Progress = new ExtractProgress(ExtractCancel = new CancellationTokenSource());
            Extracting = true;

            void ShowProgress()
            {
                ExtractStatus = Progress.Token.IsCancellationRequested
                    ? "Cancelling..."
                    : $"Extracting {Progress.Files:N0} / {totalFiles:N0} files, {HumanReadableBytes(Progress.Bytes)} of {HumanReadableBytes(totalBytes)}";
                StatusExtra = ExtractStatus;
                UpdateStatus();
            }
            ShowProgress();
            CancelExtractButton.IsEnabled = true;
            CancelExtractButton.IsVisible = true;
            var Timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            Timer.Tick += (s, args) => ShowProgress();
            Timer.Start();

            return (Progress, () =>
            {
                Extracting = false;
                Timer.Stop();
                CancelExtractButton.IsVisible = false;
                if (StatusExtra == ExtractStatus)
                {
                    StatusExtra = "";
                    UpdateStatus();
                }
            });
        }

        private static async Task ShowCancelledAsync(int files, string target)
        {
            var CancelledBox = Popup("Extraction cancelled", $"{files:N0} files were extracted to:\n{target}", ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Info);
            await CancelledBox.ShowWindowAsync();
        }

        private string ExtractStatus = "";
        private CancellationTokenSource? ExtractCancel;

        private void CancelExtractButton_Click(object? sender, RoutedEventArgs e)
        {
            CancelExtractButton.IsEnabled = false;
            ExtractCancel?.Cancel();
        }

        // written by the extraction, read by the status bar
        private sealed class ExtractProgress(CancellationTokenSource cancel)
        {
            private long _bytes;
            private int _files;
            public CancellationToken Token { get; } = cancel.Token;
            public long Bytes => Interlocked.Read(ref _bytes);
            public int Files => Volatile.Read(ref _files);
            public void Add(long bytes) => Interlocked.Add(ref _bytes, bytes);
            public void FileDone() => Interlocked.Increment(ref _files);
        }

        // counts what is written to one file and stops it when cancelled
        private sealed class ProgressStream(Stream file, ExtractProgress progress) : Stream
        {
            public override void Write(byte[] buffer, int offset, int count)
            {
                progress.Token.ThrowIfCancellationRequested();
                file.Write(buffer, offset, count);
                progress.Add(count);
            }

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                progress.Token.ThrowIfCancellationRequested();
                file.Write(buffer);
                progress.Add(buffer.Length);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && !progress.Token.IsCancellationRequested)
                    progress.FileDone();
                base.Dispose(disposing);
            }

            public override bool CanRead => false;
            public override bool CanSeek => file.CanSeek;
            public override bool CanWrite => true;
            public override long Length => file.Length;
            public override long Position { get => file.Position; set => file.Position = value; }
            public override void Flush() => file.Flush();
            public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);
            public override void SetLength(long value) => file.SetLength(value);
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // Game files keep their folders; the package's own entries (param.json, icons) go into sce_sys.
        private static (int Written, List<string> Problems) ExtractContents(
            string pkgPath, string target, List<PS5PKG.MetaPKGEntry> entries, List<PS5PKG.MetaPKGEntry> inner, bool fake, ExtractProgress progress)
        {
            var Problems = new List<string>();
            int Written = 0;
            Directory.CreateDirectory(target);

            if (fake && !inner.Any(i => i.Offset >= 0))
            {
                try { inner = FpkgReader.ListFiles(pkgPath); }
                catch (Exception ex) { Problems.Add("Game files were not extracted: " + ex.Message); }
            }

            var Used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var Outputs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var Entry in inner)
            {
                string Rel = SafeRelPath(Entry.Name);
                if (Rel.Length == 0) continue;
                if (Entry.Offset < 0)
                {
                    Problems.Add("Could not be unpacked: " + Entry.Name);
                    continue;
                }
                string FullPath = Path.Combine(target, Rel);
                Directory.CreateDirectory(Path.GetDirectoryName(FullPath)!);
                Outputs[Entry.Name] = FullPath;
                Used.Add(Rel);
            }

            if (Outputs.Count > 0)
            {
                try
                {
                    int Failed = FpkgReader.Export(pkgPath, Outputs, output => new ProgressStream(output, progress));
                    Written += Outputs.Count - Failed;
                    if (Failed > 0)
                        Problems.AddRange(Outputs.Where(o => !File.Exists(o.Value)).Select(o => "Failed: " + o.Key));
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { Problems.Add("Game files failed: " + ex.Message); }
            }

            foreach (var (Entry, Rel) in OuterFiles(entries, inner))
            {
                progress.Token.ThrowIfCancellationRequested();
                try
                {
                    string FullPath = Path.Combine(target, Rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(FullPath)!);
                    PS5PKG.ExtractMetaPKGEntry(pkgPath, Entry, FullPath);
                    Written++;
                    progress.Add(Entry.Size);
                    progress.FileDone();
                }
                catch (Exception ex) { Problems.Add($"Failed: {Entry.Name}: {ex.Message}"); }
            }

            if (Problems.Count > 0)
                File.WriteAllLines(Path.Combine(target, "extract-errors.txt"), Problems);
            return (Written, Problems);
        }

        private void ShowInternalMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ShowInternalEntries = ShowInternalMenuItem.IsChecked;
            if (CurrentMetaEntries.Count == 0)
                return;
            BuildMetaFiles();
            RebuildMetaTree();
            PopulateExportMenu();
            SelectMetaFolder("");
        }

        // only known when the files inside the package were listed
        private string UncompressedSizeText()
        {
            var Inner = NestedListing.Where(FpkgReader.IsInnerEntry).ToList();
            if (Inner.Count == 0)
                return "";
            long Size = ContentSize(CurrentMetaEntries, Inner);
            return $"{HumanReadableBytes(Size)} ({Size:N0} bytes)";
        }

        private async void PropertiesMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!PKGLoaded || string.IsNullOrEmpty(LoadedPKGPath) || !File.Exists(LoadedPKGPath))
                return;

            var Info = PS5PKG.GetContainerInfo(LoadedPKGPath);
            long FileSize = new FileInfo(LoadedPKGPath).Length;
            int Folders = MetaTreeNodes.Count > 0 ? MetaTreeNodes.Count - 1 : 0;

            var Rows = new List<(string Label, string Value)>
            {
                ("Title", GameTitleTextBlock.Text ?? ""),
                ("Title ID", StripLabel(GameIDTextBlock.Text)),
                ("Content ID", StripLabel(GameContentIDTextBlock.Text)),
                ("Region", StripLabel(GameRegionTextBlock.Text)),
                ("Version", StripLabel(GameVersionTextBlock.Text)),
                ("Version file URI", CurrentVersionFileUri),
                ("Required firmware", StripLabel(GameRequiredFirmwareTextBlock.Text)),
                ("Type", StripLabel(GameCategoryTextBlock.Text)),
                ("Package format", CurrentPKGKind),
                ("Passcode", FpkgReader.PasscodeText(LoadedPKGPath)),
                ("File", LoadedPKGPath),
                ("File size", $"{HumanReadableBytes(FileSize)} ({FileSize:N0} bytes)"),
                ("Uncompressed size", UncompressedSizeText()),
                ("Container offset", Info != null ? $"0x{Info.BaseOffset:X}" : ""),
                ("Entries", $"{CurrentMetaEntries.Count} ({Folders} folder(s), {MetaFiles.Count} file(s) listed)"),
                ("DRM type", Info != null ? $"0x{Info.DrmType:X8}" : ""),
                ("Content type", Info != null ? $"0x{Info.ContentType:X8} ({PS5PKG.DescribeContentType(Info.ContentType)})" : ""),
                ("Content flags", Info != null ? $"0x{Info.ContentFlags:X8}" : ""),
                ("SHA-256", "Computing..."),
                ("SHA-1", "Computing..."),
                ("MD5", "Computing...")
            };
            Rows = Rows.Where(r => r.Value.Length > 0).ToList();

            var PropsGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Avalonia.Thickness(18) };
            var ValueBlocks = new Dictionary<string, SelectableTextBlock>();

            for (int i = 0; i < Rows.Count; i++)
            {
                PropsGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

                var LabelBlock = new TextBlock { Text = Rows[i].Label, Opacity = 0.7, Margin = new Avalonia.Thickness(0, 0, 18, 8), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
                var ValueBlock = new SelectableTextBlock { Text = Rows[i].Value, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 0, 0, 8) };

                Grid.SetRow(LabelBlock, i);
                Grid.SetColumn(LabelBlock, 0);
                Grid.SetRow(ValueBlock, i);
                Grid.SetColumn(ValueBlock, 1);

                PropsGrid.Children.Add(LabelBlock);
                PropsGrid.Children.Add(ValueBlock);
                ValueBlocks[Rows[i].Label] = ValueBlock;
            }

            var PropertiesWindow = new Window
            {
                Title = "Properties",
                Width = 760,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = PropsGrid
            };

            var Cts = new CancellationTokenSource();
            PropertiesWindow.Closed += (s, args) => Cts.Cancel();

            string HashPath = LoadedPKGPath;
            _ = Task.Run(() => ComputeFileHashes(HashPath, Cts.Token,
                Percent => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    foreach (var Key in new[] { "SHA-256", "SHA-1", "MD5" })
                        ValueBlocks[Key].Text = $"Computing... {Percent}%";
                }),
                (Sha256Hash, Sha1Hash, Md5Hash) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    ValueBlocks["SHA-256"].Text = Sha256Hash;
                    ValueBlocks["SHA-1"].Text = Sha1Hash;
                    ValueBlocks["MD5"].Text = Md5Hash;
                })));

            if (HostWindow is Window Owner)
                await PropertiesWindow.ShowDialog(Owner);
        }

        private async Task ExportEntryAsync(PS5PKG.MetaPKGEntry Entry)
        {
            if (HostWindow is not Window window)
                return;

            if (Entry.Offset < 0)
            {
                var ListingBox = Popup("Can't extract this file", "Only the name and size of this file are available.", ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Info);
                await ListingBox.ShowWindowAsync();
                return;
            }

            var newSaveFileDialog = new SaveFileDialog() { Title = "Select a save path", InitialFileName = Path.GetFileName(SafeRelPath(Entry.Name)) };
            var selectedSaveFile = await newSaveFileDialog.ShowAsync(window);
            if (selectedSaveFile != null)
            {
                try
                {
                    if (FpkgReader.IsInnerEntry(Entry))
                        {
                        string PkgPath = CurrentPKGPath;
                        int Failed = await Task.Run(() => FpkgReader.Export(PkgPath, new Dictionary<string, string> { [Entry.Name] = selectedSaveFile }));
                        if (Failed > 0) throw new InvalidDataException("This file could not be unpacked.");
                    }
                    else
                        PS5PKG.ExtractMetaPKGEntry(CurrentPKGPath, Entry, selectedSaveFile);
                }
                catch (Exception ex)
                {
                    var FailedBox = Popup("Export failed", ex.GetBaseException().Message, ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Error);
                    await FailedBox.ShowWindowAsync();
                }
            }
        }

        private async void ExportMenuEntry_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: PS5PKG.MetaPKGEntry Entry })
                await ExportEntryAsync(Entry);
        }

        private async void ExportEntryButton_Click(object sender, RoutedEventArgs e)
        {
            if (MetaFilesListBox.SelectedItem is MetaRow { Entry: not null } Row)
            {
                await ExportEntryAsync(Row.Entry);
                return;
            }
            if (MetaFilesListBox.SelectedItem is MetaRow { IsFolder: true } Folder && Folder.Name != "..")
            {
                await ExportFolderAsync(Folder.FolderPath);
                return;
            }

            var box = Popup("Nothing selected", "Select a file or folder in the list first.", ButtonEnum.Ok, MsBox.Avalonia.Enums.Icon.Info);
            await box.ShowWindowAsync();
        }

        // ---- audio player ----

        private static string FormatTime(double seconds)
        {
            var Time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return $"{(int)Time.TotalMinutes}:{Time.Seconds:00}";
        }

        private void StopAudio()
        {
            AudioTimer?.Stop();
            if (Audio != null)
            {
                Audio.PlaybackEnded -= OnAudioPlaybackEnded;
                Audio.Dispose();
                Audio = null;
            }
            AudioPanel.IsVisible = false;
        }

        private void OnAudioPlaybackEnded()
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(AudioFinished);
        }

        private void AudioFinished()
        {
            AudioTimer?.Stop();
            AudioPlayPauseButton.Content = "Play";
            SeekSliderUpdating = true;
            AudioSeekSlider.Value = 0;
            SeekSliderUpdating = false;
            UpdateAudioTime();
        }

        private void UpdateAudioTime()
        {
            if (Audio == null)
                return;
            AudioTimeTextBlock.Text = Audio.CanSeek ? $"{FormatTime(Audio.Position)} / {FormatTime(Audio.Duration)}" : (Audio.IsPlaying ? "Playing" : "Ready");
        }

        private async Task LoadAudioAsync(PS5PKG.MetaPKGEntry Entry, int Version)
        {
            AudioPanel.IsVisible = true;
            AudioPlayPauseButton.IsEnabled = false;
            AudioStopButton.IsEnabled = false;
            AudioSeekSlider.IsEnabled = false;
            AudioPlayPauseButton.Content = "Play";
            AudioTimeTextBlock.Text = "Decoding audio...";

            try
            {
                var Wave = await Task.Run(() => AudioPlayerService.DecodeToWav(PS5PKG.ReadMetaPKGEntry(CurrentPKGPath, Entry)));
                if (Version != PreviewVersion)
                    return;

                var Player = new AudioPlayerService();
                Player.Load(Wave);
                Player.SetVolume((float)AudioVolumeSlider.Value);
                Player.PlaybackEnded += OnAudioPlaybackEnded;
                Audio = Player;

                SeekSliderUpdating = true;
                AudioSeekSlider.Maximum = Math.Max(1, Player.Duration);
                AudioSeekSlider.Value = 0;
                SeekSliderUpdating = false;
                AudioSeekSlider.IsEnabled = Player.CanSeek;
                AudioPlayPauseButton.IsEnabled = true;
                AudioStopButton.IsEnabled = true;
                UpdateAudioTime();
            }
            catch (Exception ex)
            {
                if (Version == PreviewVersion)
                    AudioTimeTextBlock.Text = "Can't play this audio: " + ex.Message;
            }
        }

        private void AudioPlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            if (Audio == null)
                return;

            if (Audio.IsPlaying)
            {
                if (Audio.CanPause) Audio.Pause();
                else Audio.Stop();
                AudioPlayPauseButton.Content = "Play";
                AudioTimer?.Stop();
                UpdateAudioTime();
            }
            else if (Audio.Play((float)AudioVolumeSlider.Value))
            {
                AudioPlayPauseButton.Content = Audio.CanPause ? "Pause" : "Stop";
                AudioTimer?.Start();
            }
            else
            {
                AudioTimeTextBlock.Text = "No audio player found (install paplay, ffplay or aplay).";
            }
        }

        private void AudioStopButton_Click(object sender, RoutedEventArgs e)
        {
            if (Audio == null)
                return;
            Audio.Stop();
            AudioFinished();
        }

        private void AudioTimer_Tick(object? sender, EventArgs e)
        {
            if (Audio == null)
                return;
            SeekSliderUpdating = true;
            AudioSeekSlider.Value = Math.Min(Audio.Position, AudioSeekSlider.Maximum);
            SeekSliderUpdating = false;
            UpdateAudioTime();
        }

        /// <summary>Called when the user switches to another tab.</summary>
        public void Deactivate()
        {
            if (Audio?.IsPlaying == true)
                AudioPlayPauseButton_Click(this, new RoutedEventArgs());
        }

        /// <summary>Called when the tab or the window is closed.</summary>
        public void Shutdown()
        {
            LoadVersion++; // drop any load that is still running
            PreviewVersion++;
            ClearMetaPreview();
        }

        // ---- recent files (shown on the empty screen) ----

        private static string RecentFilesPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PS5PKGReader", "recent.txt");

        private static List<string> LoadRecentFiles()
        {
            try
            {
                if (File.Exists(RecentFilesPath))
                    return File.ReadAllLines(RecentFilesPath).Where(File.Exists).Take(5).ToList();
            }
            catch { }
            return [];
        }

        private void AddRecentFile(string path)
        {
            try
            {
                var Files = LoadRecentFiles();
                Files.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase));
                Files.Insert(0, path);
                Directory.CreateDirectory(Path.GetDirectoryName(RecentFilesPath)!);
                File.WriteAllLines(RecentFilesPath, Files.Take(5));
            }
            catch { }
            RefreshRecentFiles();
        }

        public void RefreshRecentFiles()
        {
            RecentFilesMenuItem.Items.Clear();
            var Files = LoadRecentFiles();
            RecentFilesMenuItem.IsEnabled = Files.Count > 0;

            foreach (var RecentFile in Files)
            {
                // "_" would be read as an access key in a menu header
                var RecentItem = new MenuItem { Header = Path.GetFileName(RecentFile).Replace("_", "__"), Tag = RecentFile };
                ToolTip.SetTip(RecentItem, RecentFile);
                RecentItem.Click += RecentFileMenuItem_Click;
                RecentFilesMenuItem.Items.Add(RecentItem);
            }
        }

        private void RecentFileMenuItem_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string RecentFile })
                LoadPKGFile(RecentFile);
        }

        // ---- file hashes for the Properties window ----

        private static void ComputeFileHashes(string path, CancellationToken token, Action<int> progress, Action<string, string, string> done)
        {
            try
            {
                using var Stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
                using var Sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var Sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                using var Md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

                var Buffer = new byte[1 << 20];
                long Total = Stream.Length, Done = 0;
                int LastPercent = -1, Read;

                while ((Read = Stream.Read(Buffer, 0, Buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    Sha256.AppendData(Buffer, 0, Read);
                    Sha1.AppendData(Buffer, 0, Read);
                    Md5.AppendData(Buffer, 0, Read);

                    Done += Read;
                    int Percent = Total > 0 ? (int)(Done * 100 / Total) : 100;
                    if (Percent != LastPercent)
                    {
                        LastPercent = Percent;
                        progress(Percent);
                    }
                }

                done(Convert.ToHexString(Sha256.GetHashAndReset()).ToLowerInvariant(), Convert.ToHexString(Sha1.GetHashAndReset()).ToLowerInvariant(), Convert.ToHexString(Md5.GetHashAndReset()).ToLowerInvariant());
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                done("error: " + ex.Message, "", "");
            }
        }

        #endregion

        private async void ExportSnd0Button_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentSnd0 != null)
            {
                if (HostWindow is not Window window)
                    return;

                var newSaveFileDialog = new SaveFileDialog() { Title = "Select a save path", InitialFileName = "snd0.at9", Filters = [new FileDialogFilter() { Name = "AT9 files", Extensions = { "at9" } }] };
                var selectedSaveFile = await newSaveFileDialog.ShowAsync(window);
                if (selectedSaveFile != null)
                {
                    await File.WriteAllBytesAsync(selectedSaveFile, CurrentSnd0);
                }
            }
        }

        #region Structures & Functions

        public struct PS5PKGEntry
        {
            public string EntryOffset { get; set; }

            public string EntrySize { get; set; }

            public string EntryName { get; set; }
        }

        public struct PS5PKGScenario
        {
            public string ScenarioID { get; set; }

            public string ScenarioType { get; set; }

            public string ScenarioName { get; set; }
        }

        public struct PS5PKGChunk
        {
            public string ChunkID { get; set; }

            public string ChunkFlag { get; set; }

            public string ChunkLocus { get; set; }

            public string ChunkLanguage { get; set; }

            public string ChunkDisps { get; set; }

            public string ChunkNum { get; set; }

            public string ChunkSize { get; set; }

            public string ChunkName { get; set; }

            public string ChunkValue { get; set; }
        }

        public struct PS5PKGOuter
        {
            public string OuterID { get; set; }

            public string OuterImage { get; set; }

            public string OuterOffset { get; set; }

            public string OuterSize { get; set; }

            public string OuterChunks { get; set; }
        }

        public struct PS5PKGRootDirectory
        {
            public string DirectorySize { get; set; }

            public string DirectoryLinks { get; set; }

            public string DirectoryIMode { get; set; }

            public string DirectoryIndex { get; set; }

            public string DirectoryINode { get; set; }

            public string DirectoryName { get; set; }
        }

        public struct PS5PKGRootFile
        {
            public string FileSize { get; set; }

            public string FilePlain { get; set; }

            public string FileCompression { get; set; }

            public string FileIMode { get; set; }

            public string FileIndex { get; set; }

            public string FileINode { get; set; }

            public string FileName { get; set; }
        }

        private void HideListBoxes()
        {
            PKGContentListBox.IsVisible = false;
            PKGScenariosListBox.IsVisible = false;
            PKGChunksListBox.IsVisible = false;
            PKGOutersListBox.IsVisible = false;
            PKGImageFilesListBox.IsVisible = false;
            PKGImageDirectoriesListBox.IsVisible = false;
            MetaViewGrid.IsVisible = false;
            CurrentListViewTitleTextBlock.IsVisible = true;
        }

        private static string? GetAlternativeGameTitle(PS5Param ParamFile)
        {
            var Languages = ParamFile.LocalizedParameters;
            if (Languages == null) return null;

            if (Languages.EnGB != null) return Languages.EnGB.TitleName;
            if (Languages.JaJP != null) return Languages.JaJP.TitleName;
            if (Languages.KoKR != null) return Languages.KoKR.TitleName;
            if (Languages.ZhHant != null) return Languages.ZhHant.TitleName;
            if (Languages.ZhHans != null) return Languages.ZhHans.TitleName;
            if (Languages.ArAE != null) return Languages.ArAE.TitleName;

            return null;
        }

        public static IImage AnyBitmapToIImage(AnyBitmap initialAnyBitmap)
        {
            IImage NewImage = new Bitmap(initialAnyBitmap.GetStream());
            return NewImage;
        }

        public static string HumanReadableBytes(long bytes, bool useBinary = true)
        {
            double baseUnit = useBinary ? 1024.0 : 1000.0;
            string[] units = useBinary ? ["B", "KiB", "MiB", "GiB", "TiB"] : ["B", "kB", "MB", "GB", "TB"];

            if (bytes < 0) return "-" + HumanReadableBytes(-bytes, useBinary);
            if (bytes == 0) return "0 B";

            int exp = (int)(Math.Log(bytes) / Math.Log(baseUnit));
            exp = Math.Min(exp, units.Length - 1);
            double value = bytes / Math.Pow(baseUnit, exp);
            return $"{value:N2} {units[exp]}";
        }

        #endregion

    }

#pragma warning restore CS0618 // Type or member is obsolete

}
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Xml.Linq;

namespace G7Pro;

internal static partial class Verification
{
    internal static int VerifyFh4Platforms(string folder)
    {
        Directory.CreateDirectory(folder);
        string result=Path.Combine(folder,"fh4-platforms.txt"), root=Path.Combine(folder,"fh4-fixture-"+Guid.NewGuid().ToString("N"));
        MainWindow window=null;
        try
        {
            Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            string local=Path.Combine(root,"local"), steamRoot=Path.Combine(root,"steam");
            string steam=Path.Combine(steamRoot,"userdata","123","1293830","remote",GameConfig.FileName(Profiles.Forza));
            string xboxDir=Path.Combine(local,"Packages","Microsoft.SunriseBaseGame_8wekyb3d8bbwe","TempState","scratch",
                "User_PCLocalStorageDirectory","ConnectedStorage","InputTranslationManager");
            string xbox=Path.Combine(xboxDir,GameConfig.FileName(Profiles.Forza));
            string selector=Path.Combine(xboxDir,"LastUsedProfile"), invalid=Path.Combine(xboxDir,"Profiles");
            string wgs=Path.Combine(local,"Packages","Microsoft.SunriseBaseGame_8wekyb3d8bbwe","SystemAppData","wgs","opaque-file");
            string manual=Path.Combine(root,"alternate",GameConfig.FileName(Profiles.Forza));
            string xml=GameConfig.Asset("ForzaWheel.xml");
            var slot=XElement.Parse(xml);
            var steering=slot.Elements("Context").Single(c=>(string)c.Attribute("Context")=="0").Elements("Value")
                .Single(v=>(string)v.Attribute("Key")=="2"&&v.HasElements).Element("InputCmdLow");
            steering.SetAttributeValue("Index","6");
            string fixture="<Root>"+slot.ToString()+"<RawGameControllerInputMappingProfile UserFacingName='Gamepad'><Context Context='0'><Value Key='5' keep='original'/></Context></RawGameControllerInputMappingProfile></Root>";
            void Write(string file,string data) {Directory.CreateDirectory(Path.GetDirectoryName(file));File.WriteAllText(file,data);}
            foreach(string file in new[]{steam,xbox,manual})Write(file,fixture);
            Write(selector,"opaque selector");Write(invalid,"invalid non-XML profile");Write(wgs,"untouched WGS");
            var store=new Profiles(Path.Combine(root,"app"));
            window=new MainWindow(store,true);
            window.VerifyFh4Discovery=()=>GameConfig.DiscoverFh4([steamRoot],local);
            var page=window.VerifyPage("fh4",new Telemetry("未启动"));
            static IEnumerable<DependencyObject> All(DependencyObject node)
            {
                yield return node;
                foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                    foreach(var item in All(child))yield return item;
            }
            var entry=All(page).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="write-game-profile");
            string chosenPath=null, manualPath=null; Exception failure=null; bool reviewCompleted=false, pickerCompleted=false;
            window.VerifyManualConfigFile=()=>manualPath;
            window.VerifyConfigReviewOpened=review=>
            {
                review.Loaded+=(_,_) =>
                {
                    try
                    {
                        var canvas=(Canvas)review.Content;
                        var write=canvas.Children.OfType<Button>().Single(b=>Equals(b.Content,"确认写入"));
                        Require(canvas.Children.OfType<TextBlock>().Any(t=>t.Text.Contains(chosenPath)),"review identifies exact selected target");
                        Require(write.IsEnabled,"compatible vJoy XML supports preview and commit");
                        Require(File.ReadAllText(chosenPath)==fixture,"preview did not modify source");
                        write.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        reviewCompleted=File.ReadAllText(chosenPath)!=fixture;
                        Require(reviewCompleted,"review click wrote selected target");
                    }
                    catch(Exception e){failure=e;review.Close();}
                };
            };
            void Run(int platformIndex,string file,bool manualSelect=false)
            {
                chosenPath=file; reviewCompleted=false; pickerCompleted=false; failure=null;
                window.VerifyConfigPickerOpened=picker=>
                {
                    picker.Loaded+=(_,_) =>
                    {
                        try
                        {
                            var host=(Canvas)picker.Content;
                            var versions=host.Children.OfType<ComboBox>().Single();
                            var targets=host.Children.OfType<ListBox>().Single();
                            var preview=host.Children.OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="game-profile-preview");
                            var browse=host.Children.OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="game-profile-manual");
                            Require(versions.SelectedIndex==-1 && targets.Items.Count==0&&!preview.IsEnabled&&!browse.IsEnabled,"dual installation has no automatic target");
                            versions.SelectedIndex=platformIndex;
                            Require(targets.Items.Count==(platformIndex==0?1:2)&&!preview.IsEnabled&&browse.IsEnabled,"version selection filters exact candidate paths");
                            int Index(string target)=>Enumerable.Range(0,targets.Items.Count).Single(i=>
                                Equals(targets.Items[i].GetType().GetProperty("Path").GetValue(targets.Items[i]),target));
                            if(platformIndex==1)
                            {
                                Require(host.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("LastUsedProfile")&&t.Text.Contains("WGS")),"Store reports blocked selector and WGS without offering them");
                                targets.SelectedIndex=Index(invalid);
                                Require(!preview.IsEnabled,"invalid Store file cannot open preview");
                                Require(File.ReadAllText(invalid)=="invalid non-XML profile","invalid profile unchanged");
                                manualPath=steam;browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                Require(host.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("属于 Steam")),"wrong-platform manual path rejected");
                                manualPath=selector;browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                Require(host.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("不写入 WGS")),"manual selector rejected");
                            }
                            if(manualSelect){manualPath=file;browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                            else targets.SelectedIndex=Index(file);
                            Require(preview.IsEnabled,"explicit compatible target enables review; platform="+platformIndex+"; manual="+manualSelect+"; selected="+targets.SelectedItem+"; format="+GameConfig.TargetStatus(Profiles.Forza,file)+"; status="+string.Join(" | ",host.Children.OfType<TextBlock>().Select(t=>t.Text)));
                            preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Require(reviewCompleted,"actual picker action reaches real review and commit");
                            pickerCompleted=true;
                        }
                        catch(Exception e){failure=e;}
                        finally{if(picker.IsVisible)picker.Close();}
                    };
                };
                entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(failure!=null)throw failure;
                Require(pickerCompleted,"game-page action exercised end-to-end");
                Require(GameConfig.Backups(file,store.Root).Length==1&&File.ReadAllText(GameConfig.Backups(file,store.Root).Single().File)==fixture,
                    "selected path has exact original backup");
            }
            Run(0,steam);
            Require(File.ReadAllText(xbox)==fixture&&File.ReadAllText(manual)==fixture,"Steam write did not edit same-named Xbox or manual file");
            Run(1,xbox);
            Require(File.ReadAllText(xbox)==File.ReadAllText(steam),"same compatible XML receives identical selected-axis edits");
            Require(GameConfig.Backups(steam,store.Root).Single().File!=GameConfig.Backups(xbox,store.Root).Single().File,"independent backup histories");
            Run(1,manual,true);
            Require(File.ReadAllText(manual)==File.ReadAllText(xbox),"manual fallback uses same guarded XML preview and write");
            Require(File.ReadAllText(selector)=="opaque selector"&&File.ReadAllText(invalid)=="invalid non-XML profile"&&File.ReadAllText(wgs)=="untouched WGS","unrelated Store files remain unchanged");
            File.WriteAllText(result,"PASS: actual FH4 game-page write action, explicit dual platform selection, same filename target isolation, rejected invalid/selector/wrong-platform, manual fallback, exact backups and matching XML edits. Synthetic game files only.");
            return 0;
        }
        catch(Exception error){File.WriteAllText(result,"FAIL: "+error);return 1;}
        finally{window?.Close();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}

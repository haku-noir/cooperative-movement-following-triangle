using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

// Trial sequences (docs/trial_sequence_spec.md): the plan a researcher writes as a CSV, the seeds and displays its rows name,
// and the sequence file made from it, which is all the application reads when a session is run.
// Everything here is a pure function of its arguments; the files of a recording are reached only through the resolver passed in.
namespace FullBodyFollow
{
    [Serializable] public sealed class SequenceRow
    {
        public int number,block;
        public string kind="",condition="",display="",note="",recording_id="";
        public int first,last;
        public double rate,hold_min_s,hold_max_s;
        public int seed=-1;
        // "plan" (written in the plan), "item" or "row" (derived, spec §4.3); empty for a rest.
        public string seed_source="";
        public bool IsTrial()=>kind!=TrialSequence.Rest;
    }
    [Serializable] public sealed class SequenceDisplay { public string name=""; public SideState self=new SideState(),other=new SideState(); }
    [Serializable] public sealed class SequenceRecording { public string recording_id=""; public int transitions; public string transitions_sha256=""; }
    /// <summary>What a row's recording contributes when a sequence is built: its saved transitions and the fingerprint of that file.</summary>
    public sealed class SequenceSource { public TransitionFile file; public string sha256; }

    /// <summary>The plan file (spec §3): settings lines, a header, then one line per trial or rest, in the order they are run.</summary>
    public sealed class SequencePlan
    {
        public string seedMode="item",advance="manual";
        public double autoGapSeconds=5,firstHoldExtraSeconds=2,finalHoldSeconds=3;
        public readonly List<SequenceRow> rows=new List<SequenceRow>();
        // Line of the plan file each row came from, for error messages.
        public readonly List<int> lines=new List<int>();
        public const double MaxAutoGapSeconds=600;
        private static readonly string[] Required={"block","kind","condition","display","recording","first","last","rate","hold_min_s","hold_max_s"},Optional={"seed","note"};
        private static readonly Regex Whole=new Regex("^[0-9]+$"),Plain=new Regex("^[0-9]+(\\.[0-9]+)?$");
        public static InvalidDataException Error(int line,string message)=>new InvalidDataException("Plan line "+line+": "+message);
        /// <summary>Cells of one CSV line. A cell in double quotes may hold commas and doubled quotes.</summary>
        public static List<string> Cells(string text,int line)
        {
            var cells=new List<string>();var cell=new StringBuilder();bool quoted=false,wasQuoted=false;
            for(int i=0;i<text.Length;i++)
            {
                char c=text[i];
                if(quoted)
                {
                    if(c!='"')cell.Append(c);
                    else if(i+1<text.Length && text[i+1]=='"'){cell.Append('"');i++;}
                    else quoted=false;
                }
                else if(c=='"')
                {
                    if(cell.Length>0 || wasQuoted)throw Error(line,"a quote may only open a cell.");
                    quoted=true;wasQuoted=true;
                }
                else if(c==','){cells.Add(wasQuoted?cell.ToString():cell.ToString().Trim());cell.Clear();wasQuoted=false;}
                else if(wasQuoted && !char.IsWhiteSpace(c))throw Error(line,"text after a closing quote.");
                else if(!wasQuoted)cell.Append(c);
            }
            if(quoted)throw Error(line,"a quoted cell is not closed.");
            cells.Add(wasQuoted?cell.ToString():cell.ToString().Trim());
            return cells;
        }
        private static int Integer(string text,int line,string column)
        {
            if(!Whole.IsMatch(text) || !int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out int value))throw Error(line,column+" must be a whole number, not \""+text+"\".");
            return value;
        }
        /// <summary>A plain decimal number that single precision holds exactly as written (seven significant digits), because the playback settings are single precision.</summary>
        private static double Number(string text,int line,string column)
        {
            if(!Plain.IsMatch(text) || !double.TryParse(text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double value))throw Error(line,column+" must be a plain decimal number, not \""+text+"\".");
            if(TransitionAnalysis.Exact((float)value)!=value)throw Error(line,column+" has more digits than are kept (seven significant digits): "+text);
            return value;
        }
        public static string[] Lines(string text)=>text.Replace("\r\n","\n").Replace('\r','\n').Split('\n');
        public static SequencePlan Parse(string text)
        {
            if(text.Length>0 && text[0]=='﻿')text=text.Substring(1);
            var plan=new SequencePlan();var seen=new HashSet<string>();Dictionary<string,int> columns=null;int previousBlock=0;
            string[] lines=Lines(text);
            for(int index=0;index<lines.Length;index++)
            {
                int line=index+1;var cells=Cells(lines[index],line);
                if(cells.All(c=>c.Length==0) || cells[0].StartsWith("#"))continue;
                if(columns==null)
                {
                    if(cells[0]=="block")
                    {
                        columns=new Dictionary<string,int>();
                        for(int i=0;i<cells.Count;i++)
                        {
                            if(cells[i].Length==0)continue;
                            if(!Required.Contains(cells[i]) && !Optional.Contains(cells[i]))throw Error(line,"unknown column \""+cells[i]+"\".");
                            if(columns.ContainsKey(cells[i]))throw Error(line,"column \""+cells[i]+"\" appears twice.");
                            columns[cells[i]]=i;
                        }
                        foreach(string name in Required)if(!columns.ContainsKey(name))throw Error(line,"column \""+name+"\" is missing.");
                        continue;
                    }
                    int equals=cells[0].IndexOf('=');
                    if(equals<=0 || cells.Skip(1).Any(c=>c.Length>0))throw Error(line,"expected a setting (name=value) or the header line that starts with \"block\".");
                    string key=cells[0].Substring(0,equals).Trim(),value=cells[0].Substring(equals+1).Trim();
                    if(!seen.Add(key))throw Error(line,"setting \""+key+"\" appears twice.");
                    switch(key)
                    {
                        case "seed_mode":if(value!="item" && value!="row")throw Error(line,"seed_mode must be item or row.");plan.seedMode=value;break;
                        case "advance":if(value!="manual" && value!="auto")throw Error(line,"advance must be manual or auto.");plan.advance=value;break;
                        case "auto_gap_s":plan.autoGapSeconds=Number(value,line,key);if(plan.autoGapSeconds>MaxAutoGapSeconds)throw Error(line,"auto_gap_s must not exceed "+MaxAutoGapSeconds.ToString(CultureInfo.InvariantCulture)+".");break;
                        case "first_hold_extra_s":plan.firstHoldExtraSeconds=Number(value,line,key);break;
                        case "final_hold_s":plan.finalHoldSeconds=Number(value,line,key);break;
                        default:throw Error(line,"unknown setting \""+key+"\".");
                    }
                    if((key=="first_hold_extra_s" || key=="final_hold_s") && Number(value,line,key)>TransitionSettings.MaxHoldSeconds)throw Error(line,key+" must not exceed "+TransitionSettings.MaxHoldSeconds.ToString(CultureInfo.InvariantCulture)+".");
                    continue;
                }
                string Cell(string name)=>columns.TryGetValue(name,out int i) && i<cells.Count?cells[i]:"";
                for(int i=0;i<cells.Count;i++)if(cells[i].Length>0 && !columns.ContainsValue(i))throw Error(line,"a cell lies outside the named columns.");
                var row=new SequenceRow{number=plan.rows.Count+1,block=Integer(Cell("block"),line,"block"),kind=Cell("kind"),note=Cell("note")};
                if(row.block<1)throw Error(line,"block must be 1 or more.");
                if(row.block<previousBlock)throw Error(line,"block "+row.block+" comes after block "+previousBlock+".");
                previousBlock=row.block;
                if(row.kind==TrialSequence.Rest)
                {
                    foreach(string name in Required.Concat(Optional))
                        if(name!="block" && name!="kind" && name!="note" && Cell(name).Length>0)throw Error(line,"a rest has no "+name+".");
                }
                else if(row.kind==TrialSequence.Practice || row.kind==TrialSequence.Main)
                {
                    row.condition=Cell("condition");row.display=Cell("display");row.recording_id=Cell("recording");
                    if(row.condition.Length==0)throw Error(line,"condition is empty.");
                    // The name goes into CSV logs as it is.
                    if(row.condition.IndexOfAny(new[]{',','"'})>=0)throw Error(line,"condition must not contain a comma or a quote.");
                    if(row.display.Length==0)throw Error(line,"display is empty.");
                    if(row.recording_id.Length==0)throw Error(line,"recording is empty.");
                    row.first=Integer(Cell("first"),line,"first");row.last=Integer(Cell("last"),line,"last");
                    if(row.first<1 || row.first>row.last)throw Error(line,"first and last must satisfy 1 <= first <= last.");
                    row.rate=Number(Cell("rate"),line,"rate");row.hold_min_s=Number(Cell("hold_min_s"),line,"hold_min_s");row.hold_max_s=Number(Cell("hold_max_s"),line,"hold_max_s");
                    if(row.rate<TransitionSettings.MinRate || row.rate>TransitionSettings.MaxRate)throw Error(line,"rate must be between "+TransitionSettings.MinRate.ToString(CultureInfo.InvariantCulture)+" and "+TransitionSettings.MaxRate.ToString(CultureInfo.InvariantCulture)+".");
                    if(row.hold_min_s>row.hold_max_s || row.hold_max_s>TransitionSettings.MaxHoldSeconds)throw Error(line,"holds must satisfy 0 <= hold_min_s <= hold_max_s <= "+TransitionSettings.MaxHoldSeconds.ToString(CultureInfo.InvariantCulture)+".");
                    string seed=Cell("seed");
                    if(seed.Length>0){row.seed=Integer(seed,line,"seed");row.seed_source="plan";}
                }
                else throw Error(line,"kind must be practice, main or rest, not \""+row.kind+"\".");
                plan.rows.Add(row);plan.lines.Add(line);
            }
            if(columns==null)throw new InvalidDataException("The plan has no header line (a line that starts with \"block\").");
            if(!plan.rows.Any(r=>r.IsTrial()))throw new InvalidDataException("The plan has no trial.");
            return plan;
        }
    }
    /// <summary>Seeds derived from a text key (spec §4.3), so that any implementation gets the same seed.</summary>
    public static class SequenceSeeds
    {
        public static ulong Fnv1a64(string text)
        {
            ulong h=0xCBF29CE484222325UL;
            unchecked{foreach(byte b in Encoding.UTF8.GetBytes(text)){h^=b;h*=0x100000001B3UL;}}
            return h;
        }
        public static int Seed(string key){ulong h=Fnv1a64(key);return (int)((h^(h>>32))&0x7FFFFFFFUL);}
        public static string ItemKey(int baseSeed,string participant,string recording,int first,int last)=>
            baseSeed.ToString(CultureInfo.InvariantCulture)+"|"+participant+"|"+recording+"|"+first.ToString(CultureInfo.InvariantCulture)+"|"+last.ToString(CultureInfo.InvariantCulture);
        public static string RowKey(int baseSeed,string participant,int number)=>
            baseSeed.ToString(CultureInfo.InvariantCulture)+"|"+participant+"|row|"+number.ToString(CultureInfo.InvariantCulture);
    }
    /// <summary>Display names of a sequence row (spec §4.4): what each side shows during the trial.</summary>
    public static class SequenceDisplays
    {
        public const string Points="points",Outline="outline",AllEdges="all_edges",Unconnected="unconnected";
        private static SideState Side(Func<int,bool> vertex,Func<int,bool> edge)
        {
            var side=new SideState();
            for(int i=0;i<DisplayState.VertexCount;i++)side.vertices[i]=vertex(i);
            for(int i=0;i<DisplayState.EdgeCount;i++)side.edges[i]=edge(i);
            return side;
        }
        public static SequenceDisplay Resolve(string name)
        {
            SideState all=Side(i=>true,i=>false);
            if(name==Points)return new SequenceDisplay{name=name,self=all,other=Side(i=>true,i=>false)};
            if(name==Outline)return new SequenceDisplay{name=name,self=all,other=Side(i=>true,i=>Array.IndexOf(DisplayState.Perimeter,i)>=0)};
            if(name==AllEdges)return new SequenceDisplay{name=name,self=all,other=Side(i=>true,i=>true)};
            if(name==Unconnected)throw new NotSupportedException("Display \""+name+"\" is not implemented yet.");
            const string prefix="single_";
            foreach(string suffix in new[]{"_self1","_self5"})
            {
                if(!name.StartsWith(prefix) || !name.EndsWith(suffix) || name.Length<=prefix.Length+suffix.Length)continue;
                int part=Array.IndexOf(RenderCsv.Vertices,name.Substring(prefix.Length,name.Length-prefix.Length-suffix.Length));
                if(part<0)break;
                return new SequenceDisplay{name=name,other=Side(i=>i==part,i=>false),self=suffix=="_self1"?Side(i=>i==part,i=>false):all};
            }
            throw new ArgumentException("Unknown display \""+name+"\".");
        }
    }
    /// <summary>The sequence file (spec §4.2): everything a session needs, in the order it is run.</summary>
    [Serializable] public sealed class TrialSequence
    {
        public const string Format="fullbodyfollow-sequence",Practice="practice",Main="main",Rest="rest";
        public string format=Format;
        public int version=1;
        public string app_version="",participant_id="";
        public int base_seed;
        public string plan_name="",plan_sha256="";
        public List<string> plan_lines=new List<string>();
        public string seed_mode="item",advance="manual";
        public double auto_gap_s=5,first_hold_extra_s=2,final_hold_s=3;
        public List<SequenceDisplay> displays=new List<SequenceDisplay>();
        public List<SequenceRecording> recordings=new List<SequenceRecording>();
        public List<SequenceRow> rows=new List<SequenceRow>();

        public static string Sha256(byte[] bytes)
        {
            using(var sha=SHA256.Create())return string.Concat(sha.ComputeHash(bytes).Select(b=>b.ToString("x2",CultureInfo.InvariantCulture)));
        }
        public static void RequireSafeName(string value,string what)
        {
            if(string.IsNullOrWhiteSpace(value) || value!=value.Trim() || value.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || value=="." || value==".." || value.Contains("|"))
                throw new ArgumentException(what+" must be a nonempty filename-safe value without \"|\".");
        }
        /// <summary>The saved transitions of a recording folder under <paramref name="recordingsRoot"/>, with the fingerprint of that file.</summary>
        public static Func<string,SequenceSource> FromDisk(string recordingsRoot)=>name=>
        {
            RequireSafeName(name,"A recording name");
            string directory=Path.Combine(recordingsRoot,name);
            if(!File.Exists(Path.Combine(directory,"meta.json")))throw new InvalidDataException("No recording \""+name+"\" in "+recordingsRoot+".");
            var file=TransitionFile.Load(directory);
            if(file.recording_id!=name)throw new InvalidDataException("The folder \""+name+"\" holds the transitions of recording \""+file.recording_id+"\".");
            return new SequenceSource{file=file,sha256=Sha256(File.ReadAllBytes(TransitionFile.PathIn(directory)))};
        };
        /// <summary>The playback settings of one trial row (docs/posture_transition_spec.md §6.4).</summary>
        public TransitionSettings Settings(SequenceRow row)=>new TransitionSettings{enabled=true,first=row.first,last=row.last,rate=(float)row.rate,
            holdMinSeconds=(float)row.hold_min_s,holdMaxSeconds=(float)row.hold_max_s,firstHoldExtraSeconds=(float)first_hold_extra_s,finalHoldSeconds=(float)final_hold_s,seed=row.seed};
        /// <summary>
        /// Builds the sequence from the bytes of a plan file. Nothing but the arguments enters the result, so the same plan, participant,
        /// base seed and saved transitions give the same sequence, byte for byte once saved.
        /// </summary>
        public static TrialSequence Build(byte[] planBytes,string planName,string participant,int baseSeed,Func<string,SequenceSource> source)
        {
            RequireSafeName(participant,"The participant ID");RequireSafeName(planName,"The plan name");
            if(baseSeed<0)throw new ArgumentException("The base seed must not be negative.");
            string text=new UTF8Encoding(false,true).GetString(planBytes);
            if(text.Length>0 && text[0]=='﻿')text=text.Substring(1);
            var plan=SequencePlan.Parse(text);
            var sequence=new TrialSequence{app_version=new SessionMetadata().app_version,participant_id=participant,base_seed=baseSeed,plan_name=planName,plan_sha256=Sha256(planBytes),
                plan_lines=SequencePlan.Lines(text).ToList(),seed_mode=plan.seedMode,advance=plan.advance,auto_gap_s=plan.autoGapSeconds,first_hold_extra_s=plan.firstHoldExtraSeconds,final_hold_s=plan.finalHoldSeconds};
            var files=new Dictionary<string,SequenceSource>();
            for(int i=0;i<plan.rows.Count;i++)
            {
                var row=plan.rows[i];int line=plan.lines[i];sequence.rows.Add(row);
                if(!row.IsTrial())continue;
                try
                {
                    if(!sequence.displays.Any(d=>d.name==row.display))sequence.displays.Add(SequenceDisplays.Resolve(row.display));
                    if(!files.TryGetValue(row.recording_id,out var found))
                    {
                        found=source(row.recording_id);files[row.recording_id]=found;
                        sequence.recordings.Add(new SequenceRecording{recording_id=row.recording_id,transitions=found.file.transitions.Count,transitions_sha256=found.sha256});
                    }
                    if(row.seed_source.Length==0)
                    {
                        bool item=plan.seedMode=="item";row.seed_source=plan.seedMode;
                        row.seed=SequenceSeeds.Seed(item?SequenceSeeds.ItemKey(baseSeed,participant,row.recording_id,row.first,row.last):SequenceSeeds.RowKey(baseSeed,participant,row.number));
                    }
                    // Building the schedule checks the range against the saved transitions, the settings and the order of the hold points.
                    TransitionSchedule.Build(found.file,sequence.Settings(row),row.seed,false);
                }
                catch(Exception e) when(!(e is InvalidDataException && e.Message.StartsWith("Plan line ")))
                {
                    throw SequencePlan.Error(line,e.Message);
                }
            }
            return sequence;
        }
        public string ToJson()=>JsonUtility.ToJson(this,true);
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));string temp=path+".tmp";
            File.WriteAllText(temp,ToJson(),new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }
        public static TrialSequence Parse(string json)
        {
            var sequence=JsonUtility.FromJson<TrialSequence>(json);
            if(sequence==null || sequence.format!=Format || sequence.version!=1)throw new InvalidDataException("Not a supported sequence file.");
            sequence.Validate();return sequence;
        }
        public SequenceDisplay Display(string name)=>displays.Find(d=>d.name==name);
        public SequenceRecording RecordingOf(string id)=>recordings.Find(r=>r.recording_id==id);
        /// <summary>Checks that the file is complete and consistent in itself (spec §4.5, the last line of the table).</summary>
        public void Validate()
        {
            RequireSafeName(participant_id,"The participant ID");
            if(rows==null || displays==null || recordings==null || rows.Count==0)throw new InvalidDataException("The sequence file is incomplete.");
            if(advance!="manual" && advance!="auto")throw new InvalidDataException("advance must be manual or auto.");
            if(!double.IsFinite(auto_gap_s) || auto_gap_s<0 || auto_gap_s>SequencePlan.MaxAutoGapSeconds)throw new InvalidDataException("auto_gap_s is outside its range.");
            foreach(var d in displays)
                if(d==null || d.self==null || d.other==null || new[]{d.self,d.other}.Any(s=>s.vertices==null || s.edges==null || s.midpoints==null || s.midlines==null ||
                    s.vertices.Length!=DisplayState.VertexCount || s.edges.Length!=DisplayState.EdgeCount || s.midpoints.Length!=DisplayState.EdgeCount || s.midlines.Length!=DisplayState.MidlineCount))
                    throw new InvalidDataException("A display of the sequence file does not have five vertices, ten edges, ten midpoints and five midpoint lines per side.");
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                if(row==null || row.number!=i+1)throw new InvalidDataException("Row numbers must count from 1 in order.");
                if(row.block<1 || (i>0 && row.block<rows[i-1].block))throw new InvalidDataException("Row "+row.number+": blocks must be 1 or more and never decrease.");
                if(row.kind==Rest)continue;
                if(row.kind!=Practice && row.kind!=Main)throw new InvalidDataException("Row "+row.number+": unknown kind \""+row.kind+"\".");
                if(string.IsNullOrEmpty(row.condition) || Display(row.display)==null || RecordingOf(row.recording_id)==null || row.seed<0)throw new InvalidDataException("Row "+row.number+": condition, display, recording or seed is missing.");
                try{Settings(row).Validate();}catch(ArgumentException e){throw new InvalidDataException("Row "+row.number+": "+e.Message);}
                if(row.first<1 || row.first>row.last || row.last>RecordingOf(row.recording_id).transitions)throw new InvalidDataException("Row "+row.number+": the transitions "+row.first+" to "+row.last+" are outside the recording's "+RecordingOf(row.recording_id).transitions+".");
            }
        }
        /// <summary>
        /// The check made when a session is opened (spec §4.5): every recording is there, its saved transitions are the ones the sequence was
        /// built from and belong to the recording and the current vertex definition, and every trial's schedule can be built.
        /// Returns the planned playback time of every row (0 for a rest).
        /// </summary>
        public double[] Preflight(string recordingsRoot,VertexDefinition vertices)
        {
            var files=new Dictionary<string,TransitionFile>();
            foreach(var entry in recordings)
            {
                RequireSafeName(entry.recording_id,"A recording name");string directory=Path.Combine(recordingsRoot,entry.recording_id);
                if(!File.Exists(Path.Combine(directory,"meta.json")))throw new InvalidDataException("Recording \""+entry.recording_id+"\" is not in "+recordingsRoot+".");
                var file=TransitionFile.Load(directory);RequireUnchanged(directory,entry);
                file.RequireMatches(Recording.Load(directory),vertices);files[entry.recording_id]=file;
            }
            var seconds=new double[rows.Count];
            foreach(var row in rows)
            {
                if(!row.IsTrial())continue;
                try{seconds[row.number-1]=TransitionSchedule.Build(files[row.recording_id],Settings(row),row.seed,false).total_s;}
                catch(Exception e){throw new InvalidDataException("Row "+row.number+": "+e.Message);}
            }
            return seconds;
        }
        /// <summary>Refuses a recording whose saved transitions were replaced after the sequence was built.</summary>
        public static void RequireUnchanged(string recordingDirectory,SequenceRecording entry)
        {
            if(Sha256(File.ReadAllBytes(TransitionFile.PathIn(recordingDirectory)))!=entry.transitions_sha256)
                throw new InvalidDataException("The saved transitions of recording \""+entry.recording_id+"\" changed after this sequence was built. Build the sequence again.");
        }
    }
    /// <summary>session_trials.csv of a session (spec §6.2).</summary>
    public sealed class SequenceAttempt
    {
        public SequenceRow row;
        public int attempt;
        public string result="",folder="";
        public bool valid,superseded;
        public double opened_s,closed_s;
    }
    public static class SequenceTable
    {
        public const string Completed="completed",Stopped="stopped",Skipped="skipped";
        public static string Header()=>"row,block,kind,condition,display,recording_id,first,last,rate,hold_min_s,hold_max_s,seed,attempt,result,trial_valid,superseded,trial_folder,opened_s,closed_s";
        public static string Line(SequenceAttempt a)
        {
            var r=a.row;string I(int v)=>v.ToString(CultureInfo.InvariantCulture);
            return string.Join(",",new[]{I(r.number),I(r.block),r.kind,r.condition,r.display,r.recording_id,I(r.first),I(r.last),Csv.Number(r.rate),Csv.Number(r.hold_min_s),Csv.Number(r.hold_max_s),I(r.seed),
                I(a.attempt),a.result,a.result==Skipped?"":a.valid?"1":"0",a.superseded?"1":"0",a.folder,Csv.Number(a.opened_s),Csv.Number(a.closed_s)});
        }
        /// <summary>All lines of the table; an attempt is superseded when the same row was run again later.</summary>
        public static List<string> Lines(IList<SequenceAttempt> attempts)
        {
            var lines=new List<string>{Header()};
            for(int i=0;i<attempts.Count;i++)
            {
                var a=attempts[i];a.superseded=false;
                if(a.attempt>0)for(int k=i+1;k<attempts.Count;k++)if(attempts[k].row.number==a.row.number && attempts[k].attempt>0)a.superseded=true;
                lines.Add(Line(a));
            }
            return lines;
        }
    }
}

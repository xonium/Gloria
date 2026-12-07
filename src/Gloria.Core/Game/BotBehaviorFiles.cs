namespace Gloria.Core.Game;

/// <summary>
/// The behavior tree that makes scenario bots hold their spots and shoot (<see cref="BotBehavior.HoldAndShoot"/>).
/// Measured on CS2 build 14201 (see <c>docs/scenario-bots.md</c>):
/// <list type="bullet">
/// <item><c>mp_bot_ai_bt</c> takes a text KV3 file by absolute path, and so do the tree's <c>config</c> and its
/// subtrees' <c>file</c>, so the files live in Gloria's data folder and nothing is written to the CS2 install.</item>
/// <item>It is read when a bot is added, and the bot keeps it after the convar is set back to <c>""</c>.
/// <c>mp_bot_ai_bt_clear_cache</c> makes CS2 read changed files again.</item>
/// <item>The tree is CS2's deathmatch tree without buying, investigating, hunting and <c>action_combat_positioning</c>
/// (which strafes in a fight): nothing in it moves the bot.</item>
/// <item>The vision module is CS2's with a longer reach: the stock one only sees enemies within 1500 units.</item>
/// <item>The config has nine skill levels; which one CS2 gives a bot isn't known, so every level gets the
/// chosen difficulty's values, copied from CS2's fair, normal, very_hard and elite levels.</item>
/// </list>
/// </summary>
public static class BotBehaviorFiles
{
    public const string TreeFile = "hold.kv3";

    public const string VisionFile = "vision.kv3";

    public const string ConfigFile = "config.kv3";

    /// <summary>How far the bots see enemies, in units.</summary>
    public const int VisionRange = 4000;

    private const string Header =
        "<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:generic:version{7412167c-06e9-4698-aff2-e63eb59037e7} -->";

    private static readonly string[] Levels = ["default", "low", "fair", "normal", "tough", "hard", "very_hard", "expert", "elite"];

    /// <summary>The seconds a bot of that difficulty takes to react once it is engaged, as the options show it.</summary>
    public static double ReactionTime(BotDifficulty difficulty) => difficulty switch
    {
        BotDifficulty.Easy => 0.5,
        BotDifficulty.Normal => 0.4,
        BotDifficulty.Hard => 0.25,
        _ => 0.12,
    };

    /// <summary>A path as the console and KV3 take it: forward slashes.</summary>
    public static string GamePath(string path) => path.Replace('\\', '/');

    /// <summary>The files to write into <paramref name="folder"/>, by file name.</summary>
    public static IReadOnlyDictionary<string, string> For(string folder, BotDifficulty difficulty) =>
        new Dictionary<string, string>
        {
            [TreeFile] = Tree(GamePath(Path.Combine(folder, ConfigFile)), GamePath(Path.Combine(folder, VisionFile))),
            [VisionFile] = Vision,
            [ConfigFile] = Config(difficulty),
        };

    private static string Tree(string config, string vision) => $$"""
        {{Header}}
        {
        	config = "{{config}}"
        	root =
        	{
        		type = "decorator_bot_service"
        		memory_to_expire =
        		[
        			{ key = "ShortTermAttackMemory" time = 0.7 distance = 0 },
        			{ key = "LongTermMemory" time = 10 distance = 500 }
        		]
        		child =
        		{
        			type = "parallel"
        			children =
        			[
        				{
        					type = "decorator_repeat"
        					child =
        					{
        						type = "subtree"
        						file = "{{vision}}"
        						name = "MemorizeEnemiesVision"
        					}
        				},
        				{
        					type = "decorator_repeat"
        					child =
        					{
        						type = "selector"
        						children =
        						[
        							// Face whoever is shooting at us.
        							{
        								type = "decorator_sensor"
        								entity_type_filter = "DAMAGE"
        								output = "Damage"
        								priority = 0
        								child =
        								{
        									type = "condition_is_empty"
        									input = "Damage"
        									negated = 1
        									child = { type = "action_aim" input = "Damage" acquire_only = 1 }
        								}
        							},
        							// Aim and shoot at an enemy we see, without moving.
        							{
        								type = "decorator_picker_reaction_time"
        								input = "ShortTermAttackMemory"
        								output = "Enemy"
        								child =
        								{
        									type = "decorator_picker_max_score"
        									input = "Enemy"
        									child =
        									{
        										type = "condition_is_empty"
        										input = "Enemy"
        										negated = 1
        										child =
        										{
        											type = "parallel"
        											children =
        											[
        												{ type = "decorator_repeat" child = { type = "action_aim" input = "Enemy" ready = "AimReady" } },
        												{ type = "decorator_repeat" child = { type = "action_attack" input = "Enemy" output = "Attacking" ready = "AimReady" } }
        											]
        										}
        									}
        								}
        							},
        							{ type = "action_wait" wait_time_min = 0.2 wait_time_max = 0.2 }
        						]
        					}
        				}
        			]
        		}
        	}
        }
        """;

    private static readonly string Vision = $$"""
        {{Header}}
        {
        	type = "decorator_sensor"
        	shape = { type = "sensor_shape_fov" }
        	entity_type_filter = "PLAYERS"
        	team_filter = "ENEMY"
        	output = "Vision"
        	priority = 0
        	child =
        	{
        		type = "decorator_picker_nearby"
        		input = "Vision"
        		cutoff_distance = {{VisionRange}}
        		child =
        		{
        			type = "decorator_picker_visible"
        			input = "Vision"
        			child =
        			{
        				type = "decorator_set_reaction_time"
        				input = "Vision"
        				child =
        				{
        					type = "decorator_memory"
        					input = "Vision"
        					output = "ShortTermAttackMemory"
        					child =
        					{
        						type = "decorator_memory"
        						input = "Vision"
        						output = "LongTermMemory"
        					}
        				}
        			}
        		}
        	}
        }
        """;

    private static string Config(BotDifficulty difficulty)
    {
        var skill = Skill(difficulty).Replace("\n", "\n\t\t", StringComparison.Ordinal);
        var levels = Levels.Select(level => $"\t{level} =\n\t{{\n\t\t{skill}\n\t}}");
        return $"{Header}\n{{\n{string.Join("\n", levels)}\n}}\n";
    }

    // The attack rows are, per weapon class: duration, duration deviation, cadence, cooldown, cooldown deviation.
    // Classes in order: knife, pistol, SMG; rifle, shotgun, sniper; machine gun, C4, taser; grenade, equipment,
    // stackable item; unknown. -1 is "doesn't attack with it".
    private static string Skill(BotDifficulty difficulty) => difficulty switch
    {
        BotDifficulty.Easy => Common("""
            aim_target_acquisition_lerp_time = 0.45
            aim_target_acquisition_lerp_time_deviation = 0.1
            aim_target_acquisition_angle_penalty = 5
            aim_target_acquisition_angle_penalty_reduction_ratio = 0.7
            aim_target_acquisition_angle_lerp_bias = 0.5
            aim_target_tracking_lerp_time = 0.55
            aim_target_tracking_focus_interval = 0.3
            aim_target_tracking_focus_interval_deviation = 0.05
            aim_target_tracking_angle_lerp_bias = 0.5
            aim_punch_angle_reaction_chance = 0.5
            look_around_focus_interval = 0.9
            look_around_focus_interval_deviation = 0.4
            look_around_lerp_time = 0.55
            look_around_lerp_time_deviation = 0.1
            reaction_time = 0.5
            combat_crouch_chance = 0.05
            combat_dodge_command_duration = 1.3
            combat_dodge_command_duration_deviation = 0.2
            """, pistol: "0.9, 0.2, 0.6, 0.15, 0.05", smg: "0.42, 0.08, 0.0, 0.15, 0.05", rifle: "0.95, 0.25, 0.0, 0.65, 0.15",
            shotgun: "0.3, 0.0, 0.0, 0.65, 0.0", machineGun: "1.05, 0.15, 0.0, 0.65, 0.15"),
        BotDifficulty.Normal => Common("""
            aim_target_acquisition_lerp_time = 0.4
            aim_target_acquisition_lerp_time_deviation = 0.1
            aim_target_acquisition_angle_penalty = 5
            aim_target_acquisition_angle_penalty_reduction_ratio = 0.6
            aim_target_acquisition_angle_lerp_bias = 0.5
            aim_target_tracking_lerp_time = 0.5
            aim_target_tracking_focus_interval = 0.275
            aim_target_tracking_focus_interval_deviation = 0.05
            aim_target_tracking_angle_lerp_bias = 0.5
            aim_punch_angle_reaction_chance = 0.55
            look_around_focus_interval = 0.85
            look_around_focus_interval_deviation = 0.4
            look_around_lerp_time = 0.5
            look_around_lerp_time_deviation = 0.05
            reaction_time = 0.4
            combat_crouch_chance = 0.1
            combat_dodge_command_duration = 1.2
            combat_dodge_command_duration_deviation = 0.2
            """, pistol: "0.95, 0.25, 0.5, 0.15, 0.05", smg: "0.42, 0.07, 0.0, 0.15, 0.05", rifle: "0.22, 0.07, 0.0, 0.45, 0.15",
            shotgun: "0.3, 0.0, 0.0, 0.95, 0.25", machineGun: "0.75, 0.15, 0.0, 0.3, 0.1"),
        BotDifficulty.Hard => Common("""
            aim_target_acquisition_lerp_time = 0.3
            aim_target_acquisition_lerp_time_deviation = 0.1
            aim_target_acquisition_angle_penalty = 5
            aim_target_acquisition_angle_penalty_reduction_ratio = 0.45
            aim_target_acquisition_angle_lerp_bias = 0.3
            aim_target_tracking_lerp_time = 0.4
            aim_target_tracking_focus_interval = 0.2
            aim_target_tracking_focus_interval_deviation = 0.05
            aim_target_tracking_angle_lerp_bias = 0.5
            aim_punch_angle_reaction_chance = 0.7
            look_around_focus_interval = 0.7
            look_around_focus_interval_deviation = 0.2
            look_around_lerp_time = 0.35
            look_around_lerp_time_deviation = 0.05
            reaction_time = 0.25
            combat_crouch_chance = 0.22
            combat_dodge_command_duration = 0.95
            combat_dodge_command_duration_deviation = 0.15
            """, pistol: "0.95, 0.25, 0.35, 0.05, 0.0", smg: "0.4, 0.1, 0.0, 0.175, 0.025", rifle: "0.225, 0.075, 0.0, 0.2, 0.05",
            shotgun: "0.3, 0.0, 0.0, 0.3, 0.05", machineGun: "0.9, 0.3, 0.0, 0.25, 0.05"),
        _ => Common("""
            aim_target_acquisition_lerp_time = 0.15
            aim_target_acquisition_lerp_time_deviation = 0.05
            aim_target_acquisition_angle_penalty = 4
            aim_target_acquisition_angle_penalty_reduction_ratio = 0.2
            aim_target_acquisition_angle_lerp_bias = 0.3
            aim_target_tracking_lerp_time = 0.15
            aim_target_tracking_focus_interval = 0.06
            aim_target_tracking_focus_interval_deviation = 0.03
            aim_target_tracking_angle_lerp_bias = 0.3
            aim_punch_angle_reaction_chance = 0.95
            look_around_focus_interval = 0.4
            look_around_focus_interval_deviation = 0.2
            look_around_lerp_time = 0.15
            look_around_lerp_time_deviation = 0.05
            reaction_time = 0.12
            combat_crouch_chance = 0.33
            combat_dodge_command_duration = 0.95
            combat_dodge_command_duration_deviation = 0.15
            """, pistol: "0.95, 0.25, 0.2, 0.05, 0.0", smg: "0.425, 0.075, 0.0, 0.125, 0.025", rifle: "0.155, 0.035, 0.0, 0.15, 0.05",
            shotgun: "0.3, 0.0, 0.0, 0.25, 0.05", machineGun: "0.9, 0.3, 0.0, 0.15, 0.05"),
    };

    /// <summary>A level's values: those that differ by difficulty, then those every level of CS2's config shares.</summary>
    private static string Common(string varying, string pistol, string smg, string rifle, string shotgun, string machineGun)
    {
        const string none = "[ -1.0, -1.0, -1.0, -1.0, -1.0 ]";
        return $"""
            {varying}
            aim_target_acquisition_angle_penalty_deviation = 1.5
            aim_target_acquisition_angle_tolerance = 1.0
            aim_target_tracking_lerp_time_deviation = 0.1
            aim_ready_angle_tolerance = 3.0
            aim_new_target_angle_tolerance = 30.0
            aim_max_duration = 1.1
            aim_max_duration_deviation = 0.3
            look_around_awareness_yaw_range = 60
            look_around_awareness_pitch_range = 20
            look_around_lerp_bias = 0.25
            attack =
            [
            	{none}, [ {pistol} ], [ {smg} ],
            	[ {rifle} ], [ {shotgun} ], [ 0.22, 0.07, 0.0, 2.0, 0.0 ],
            	[ {machineGun} ], {none}, {none},
            	{none}, {none}, {none},
            	{none}
            ]
            """;
    }
}

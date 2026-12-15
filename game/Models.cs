using Godot;
using V = Godot.Vector3;
using static System.MathF;

namespace FlightLab;

internal class Models
{
    readonly Dictionary<string, StandardMaterial3D> materials = new();
    StandardMaterial3D Paint(string color)
    {
        if (!materials.TryGetValue(color, out var paint))
        {
            paint = new StandardMaterial3D { AlbedoColor = new Color(color), CullMode = BaseMaterial3D.CullModeEnum.Disabled };
            materials.Add(color, paint);
        }
        return paint;
    }
    MeshInstance3D Add(Node3D root, Mesh mesh, V pos, string color)
    {
        var obj = new MeshInstance3D { Mesh = mesh, Position = pos, MaterialOverride = Paint(color) };
        root.AddChild(obj);
        return obj;
    }
    public Node3D Box(Node3D parent, V pos, V size, string color) =>
        Add(parent, new BoxMesh { Size = size }, pos, color);
    Node3D Round(Node3D parent, V pos, float top, float bottom, float height, string color, int sides = 12) =>
        Add(parent, new CylinderMesh { TopRadius = top, BottomRadius = bottom, Height = height, RadialSegments = sides }, pos, color);

    // Closed tapered slab, used for the swept wings, elevators and fins.
    void Panel(Node3D parent, string color, V thickness, params V[] edge)
    {
        var m = new SurfaceTool();
        m.Begin(Mesh.PrimitiveType.Triangles);
        void Face(V a, V b, V c)
        {
            var n = (b - a).Cross(c - a).Normalized();
            if (n.Y < 0) n = -n;
            m.SetNormal(n); m.AddVertex(a); m.AddVertex(b); m.AddVertex(c);
        }
        var t = thickness * .5f;
        for (int i = 1; i < edge.Length - 1; i++)
        {
            Face(edge[0] + t, edge[i] + t, edge[i + 1] + t);
            Face(edge[0] - t, edge[i + 1] - t, edge[i] - t);
        }
        for (int i = 0; i < edge.Length; i++)
        {
            var a = edge[i]; var b = edge[(i + 1) % edge.Length];
            Face(a + t, b + t, b - t); Face(a + t, b - t, a - t);
        }
        Add(parent, m.Commit(), V.Zero, color);
    }

    public (Node3D gear, Node3D hook) Plane(Node3D jet, string trim = "f56126", string blue = "16476a")
    {
        const string white = "e5edf1", dark = "1d3143";
        Node3D Body(float z, float start, float end, float len, string c)
        {
            var part = Round(jet, new(0, 0, z), start, end, len, c, 16);
            part.RotationDegrees = new(-90, 0, 0);
            return part;
        }
        Body(-6.6f, .06f, .84f, 3.2f, blue);
        Body(-3.4f, .84f, 1.07f, 3.2f, white);
        Body(.7f, 1.07f, 1.05f, 5, white);
        Body(4.45f, 1.05f, .64f, 2.5f, "a8bcc9");
        Body(5.94f, .67f, .6f, .48f, dark);
        Body(6.22f, .49f, .46f, .13f, trim);
        Body(6.31f, .39f, .37f, .08f, "542e2b");
        var glass = Add(jet, new SphereMesh(), new(0, .76f, -2.8f), "153d55");
        glass.Scale = new(1.47f, .79f, 4.45f);
        var gear = new Node3D(); jet.AddChild(gear);
        foreach (int s in new[] { -1, 1 })
        {
            V Wing(float x, float z) => new(x * s, 0, z);
            Panel(jet, white, V.Up * .18f, Wing(.76f, -3.7f), Wing(6.65f, 1.67f), Wing(6.65f, 2.59f), Wing(.76f, 2.14f));
            Panel(jet, blue, V.Up * .19f, Wing(4.7f, -.2f), Wing(6.7f, 1.65f), Wing(6.7f, 2.62f), Wing(4.7f, 2.48f));
            Panel(jet, trim, V.Up * .2f, Wing(5.45f, .47f), Wing(6.05f, 1.04f), Wing(6.05f, 2.6f), Wing(5.45f, 2.55f));
            Panel(jet, "b3cbd6", V.Up * .2f, Wing(1.3f, 1.52f), Wing(4.5f, 1.86f), Wing(4.5f, 2.38f), Wing(1.3f, 2.11f));
            Panel(jet, blue, V.Up * .16f, Wing(.6f, 2.73f), Wing(3.45f, 5), Wing(3.35f, 5.72f), Wing(.58f, 5.18f));
            Panel(jet, trim, V.Up * .18f, Wing(2.79f, 4.44f), Wing(3.15f, 4.73f), Wing(3.1f, 5.67f), Wing(2.73f, 5.6f));
            V Fin(float h, float z) => new(s * (.83f + .24f * h), h, z);
            Panel(jet, blue, V.Right * .16f, Fin(.12f, 1.65f), Fin(2.7f, 4.1f), Fin(2.7f, 5.22f), Fin(.12f, 4.85f));
            Panel(jet, trim, V.Right * .18f, Fin(2.29f, 3.68f), Fin(2.71f, 4.1f), Fin(2.71f, 5.23f), Fin(2.29f, 5.16f));
            Box(jet, new(s * 1.01f, -.22f, .1f), new(.66f, .79f, 5.1f), "a0bccb");
            Box(jet, new(s * 1.02f, -.21f, -2.47f), new(.52f, .59f, .06f), dark);
            Box(jet, new(s * 1.18f, .206f, .15f), new(.16f, .03f, 4.8f), trim);
        }
        const float hub = Flight.WheelRadius - Flight.Wheel;
        foreach (var loc in new V[] { new(-Flight.MainX, hub, Flight.MainZ), new(Flight.MainX, hub, Flight.MainZ), new(0, hub, Flight.NoseZ) })
        {
            var strut = new Node3D();
            gear.AddChild(strut);
            Round(strut, loc + V.Up * .55f, .082f, .087f, 1.12f, "a7b6bc");
            Round(strut, loc, Flight.WheelRadius, Flight.WheelRadius, .27f, "202935").RotationDegrees = new(0, 0, 90);
        }
        var hook = Box(jet, new(0, -1, 4.5f), new(.085f, .085f, 1.68f), dark);
        hook.RotationDegrees = new(41, 0, 0);
        return (gear, hook);
    }

    public Node3D WindSocks(List<Node3D> sleeves)
    {
        var root = new Node3D();
        foreach (float z in new[] { 1100f, 780f, 460f })
        {
            var foot = new V(43, 0, z);
            Round(root, foot + V.Up * 4, .09f, .16f, 8, "f8fbff");
            var sleeve = new Node3D { Position = foot + V.Up * 8 };
            root.AddChild(sleeve);
            for (int i = 0; i < 5; i++)
                Round(sleeve, V.Down * (.5f + i), .78f - i * .1f, .68f - i * .1f, 1,
                    i % 2 == 0 ? "ff5516" : "fff9ec");
            sleeves.Add(sleeve);
        }
        return root;
    }

    public Node3D Shore(bool panoramic = false)
    {
        var root = new Node3D();
        var surface = Add(root, new PlaneMesh { Size = new(40000, 40000) }, V.Zero, "135c7f");
        surface.MaterialOverride = new ShaderMaterial { Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, fog_disabled;
            uniform float haze_distance = 8500.0;
            varying vec2 ground;
            void vertex() { ground = VERTEX.xz; }
            void fragment() {
                float s = -ground.y;
                float beach = 320.0 + 132.0*sin(s/385.0) + 124.0*sin(s/630.0) + 31.0*sin(s/96.0);
                float water = ground.x - beach;
                float wave = sin(s*.36 + 1.5*sin(ground.x*.08)) + sin(s*.18 - ground.x*.04);
                vec3 sea = mix(vec3(.14,.69,.73), vec3(.075,.37,.54), smoothstep(0.0,350.0,water));
                sea += vec3(.1,.14,.14) * smoothstep(1.73,1.98,wave);
                vec3 land = vec3(.42,.63,.41) + .025*sin(ground.x*.008 + s*.012);
                land = mix(land,vec3(.94,.84,.63),smoothstep(-45.0,-40.0,water));
                vec3 color = mix(land,sea,smoothstep(-2.0,3.0,water));
                color = mix(color,vec3(.93,1.0,1.0),1.0-smoothstep(2.0,9.0,abs(water-wave*3.0)));
                ALBEDO = mix(color,vec3(.77,.87,.93),smoothstep(300.0,haze_distance,length(VERTEX)));
            }
            """ } };
        if (panoramic) ((ShaderMaterial)surface.MaterialOverride).SetShaderParameter("haze_distance", 26000f);
        var trees = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new CylinderMesh { TopRadius = .05f, BottomRadius = 8, Height = 26, RadialSegments = 6 },
            InstanceCount = 1200
        };
        var rng = new Random(52);
        for (int i = 0; i < trees.InstanceCount; i += 15)
        {
            float x = rng.Next(-1350, -90), z = rng.Next(-7000, 400);
            for (int j = 0; j < 15; j++)
            {
                float scale = .5f + rng.NextSingle();
                var pos = new V(x + rng.Next(-85, 85), 13 * scale, z + rng.Next(-85, 85));
                trees.SetInstanceTransform(i + j, new Transform3D(Basis.Identity.Scaled(V.One * scale), pos));
            }
        }
        root.AddChild(new MultiMeshInstance3D { Multimesh = trees, MaterialOverride = Paint("255d54") });
        return root;
    }

    // Local forward is -Z. Only the scene clock places the commuter and balloon.
    public Node3D Commuter(bool turning = false)
    {
        var body = new Node3D();
        const string white = "fcfaf0", glass = "143047";
        string blue = turning ? "b74320" : "145689", cyan = turning ? "ffb63c" : "1dccc2";
        void Tube(float z, float front, float back, float length, string color)
        {
            Round(body, new(0, 0, z), front, back, length, color, 20).RotationDegrees = new(-90, 0, 0);
        }
        Tube(-9, .28f, 1.3f, 2, white);
        Tube(-7.4f, 1.3f, 1.46f, 1.2f, glass);
        Tube(-1.4f, 1.46f, 1.46f, 10.8f, white);
        Tube(4.38f, 1.46f, 1.31f, .76f, blue);
        Tube(4.96f, 1.31f, 1.23f, .4f, cyan);
        Tube(7.48f, 1.23f, .24f, 4.64f, white);
        Panel(body, blue, V.Right * .24f, new(0, 0, 5.5f), new(0, 4, 8.2f), new(0, 4, 9.7f), new(0, 0, 9.6f));
        foreach (int side in new[] { -1, 1 })
        {
            V Wing(float x, float z) => new(side * x, .95f, z);
            Panel(body, white, V.Up * .3f, Wing(0, -3), Wing(11.4f, -.9f), Wing(11.4f, .7f), Wing(0, 1));
            Panel(body, cyan, V.Up * .34f, Wing(10, -1.15f), Wing(11.4f, -.9f), Wing(11.4f, .7f), Wing(10, .74f));
            Panel(body, white, V.Up * .21f, Wing(0, 6), Wing(4.4f, 7.9f), Wing(4.4f, 9), Wing(0, 8.8f));
            for (int j = 0; j < 10; j++)
                Box(body, new(side * 1.44f, .15f, -5.9f + j * .95f), new(.08f, .44f, .55f), glass);
            Box(body, new(side * 1.4f, -.36f, -1.45f), new(.12f, .18f, 10.6f), blue);
            Box(body, new(side * 1.31f, -.66f, -1.45f), new(.12f, .12f, 10.6f), cyan);
            var nacelle = new V(side * 4, .1f, -1.6f);
            Round(body, nacelle, .7f, .5f, 3.8f, blue).RotationDegrees = new(-90, 0, 0);
            Round(body, nacelle + V.Forward * 2, .58f, .6f, .25f, glass).RotationDegrees = new(-90, 0, 0);
        }
        return body;
    }

    Node3D Balloon()
    {
        var body = new Node3D();
        var canopy = Add(body, new SphereMesh { Radius = 12, Height = 26, RadialSegments = 64, Rings = 32 },
            V.Up * 4, "ffae34");
        canopy.MaterialOverride = new ShaderMaterial { Shader = new Shader { Code = """
            shader_type spatial;
            void vertex() {
                float rib = 0.98 + 0.02 * cos(UV.x * 100.53096);
                VERTEX.xz *= rib * (1.0 - 0.55 * smoothstep(0.52, 1.0, UV.y));
            }
            void fragment() {
                float stripe = step(0.5, fract(UV.x * 8.0));
                vec3 fabric = mix(vec3(0.98,0.18,0.32), vec3(1.0,0.71,0.13), stripe);
                float band = abs(UV.y - 0.55);
                if (band < 0.045 || abs(band - 0.08) < 0.01) fabric = vec3(1.0,0.97,0.84);
                ALBEDO = fabric;
            }
            """ } };
        Round(body, V.Down * 8.6f, 2.7f, 2.1f, 1.7f, "a23441");
        foreach (int x in new[] { -1, 1 })
            foreach (int z in new[] { -1, 1 })
                Box(body, new(x * 1.36f, -11.5f, z * 1.36f), new(.14f, 5.5f, .14f), "422e31");
        Box(body, V.Down * 15.25f, new(3.4f, 3.2f, 3.4f), "ae552a");
        Box(body, V.Down * 13.7f, new(3.7f, .6f, 3.7f), "f7b251");
        return body;
    }

    public Node3D Coast(CoastJudge course, Dictionary<string, Node3D> moving)
    {
        var root = new Node3D();
        static V Position(CoastPoint p) => new((float)p.X, (float)p.H, -(float)p.S);
        var geometry = course.Geometry;
        float radius = (float)geometry.GateRadius;
        var hoop = new TorusMesh { OuterRadius = radius + 3, InnerRadius = radius, Rings = 64 };
        foreach (var stage in geometry.Stages)
        {
            foreach (var gate in stage)
            {
                var center = Position(gate.Center);
                var ring = Add(root, hoop, center, "087986");
                ring.RotationDegrees = new(90, 0, 0);
                for (int i = 0; i < 8; i++)
                {
                    float angle = i * Tau / 8;
                    var radial = new V(Cos(angle), Sin(angle), 0);
                    var stripe = Box(root, center + radial * (radius + 2), new(4, 7, 3.4f), "77ffdd");
                    stripe.Rotation = new(0, 0, angle);
                }
            }
        }
        foreach (var sphere in geometry.Solids)
        {
            float r = (float)sphere.Radius;
            var center = Position(sphere.Center);
            if (sphere.Kind != CoastKind.Solid)
            {
                bool airliner = sphere.Kind == CoastKind.Traffic;
                var node = airliner ? Commuter() : Balloon();
                node.Position = center;
                node.Scale = V.One * (r / (airliner ? 12 : 18));
                root.AddChild(node);
                moving.Add(sphere.Id, node);
                continue;
            }
            var buoy = Add(root, new SphereMesh { Radius = r, Height = r * 2 }, center, "fa4b1c");
            buoy.MaterialOverride = new ShaderMaterial { Shader = new Shader { Code = """
                shader_type spatial;
                void fragment() {
                    float band = 1.0 - smoothstep(.050, .053, abs(UV.y - .5));
                    ALBEDO = mix(vec3(.96,.055,.012),vec3(1.0,.94,.78),band);
                }
                """ } };
        }
        foreach (var beacon in geometry.Beacons)
        {
            var foot = Position(beacon);
            Round(root, foot + V.Up * 23, 4, 7, 46, "fff7df");
            Round(root, foot + V.Up * 32, 5, 5.5f, 8, "ff592d");
            Round(root, foot + V.Up * 47, 7, 7, 3, "153d55");
            Round(root, foot + V.Up * 52, 4, 4, 7, "ffc041");
            Round(root, foot + V.Up * 58, 0, 6, 5, "ff592d");
        }
        return root;
    }

    public void SkyLight(Node3D scene, bool coast = false, bool panoramic = false)
    {
        var sky = new Sky
        {
            SkyMaterial = new ProceduralSkyMaterial
            {
                SkyTopColor = new("164e9a"),
                SkyCurve = .25f,
                SkyHorizonColor = new(coast ? "c4deed" : "f9ede1"),
                GroundHorizonColor = new(coast ? "c4deed" : "cfe5ec"),
                GroundBottomColor = new(coast ? "c4deed" : "56778c")
            }
        };
        scene.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Sky,
                Sky = sky,
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new("d3e6ff"),
                AmbientLightEnergy = .34f,
                FogEnabled = true,
                FogLightColor = new("c5dfed"),
                FogSkyAffect = .05f,
                FogDensity = panoramic ? .000038f : .00016f
            }
        });
        scene.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new(-38, -38, 0),
            LightEnergy = .59f,
            LightColor = new("ffedcf"),
            ShadowEnabled = true,
            DirectionalShadowMaxDistance = 180
        });
    }

    public Node3D World(Node3D scene, Node3D ship)
    {
        SkyLight(scene);
        var world = new Node3D();
        scene.AddChild(world);
        // Shorter triangles keep runway paint and turf separated at shallow camera angles.
        var water = Add(world, new PlaneMesh { Size = new(40000, 80000), SubdivideWidth = 79, SubdivideDepth = 159 },
            new(20468, -1.5f, 0), "135c7f");
        water.MaterialOverride = new ShaderMaterial { Shader = new Shader { Code = """
            shader_type spatial;
            varying vec2 sea;
            void vertex(){ sea=(MODEL_MATRIX*vec4(VERTEX,1.0)).xz; }
            void fragment(){
                float wave=sin(sea.y*.62+sin(sea.x*.12)*2.0)
                        +.7*sin(sea.y*1.37+sea.x*.34)
                        +.6*sin(sea.y*2.45-sea.x*.15);
                float near_water=1.0-smoothstep(100.0,950.0,length(VERTEX));
                ALBEDO=vec3(.034,.295,.438)+vec3(.04,.135,.15)*near_water*
                    (wave*.45+smoothstep(1.65,2.25,wave));
                ROUGHNESS=.87;
            }
            """ } };
        Add(world, new PlaneMesh { Size = new(40000, 60000), SubdivideWidth = 159, SubdivideDepth = 239 },
            new(-19510, 0, 0), "70905a");
        Box(world, new(479, .01f, 0), new(22, .1f, 6000), "e2c988");
        void Pavement(float x, float y, float width, float length, string color) =>
            Add(world, new PlaneMesh { Size = new(width, length), SubdivideDepth = 53 },
                new(x, y, Flight.StripZ), color);
        Pavement(0, .035f, 68, Flight.StripLength, "909697");
        Pavement(0, .0635f, Flight.StripWidth, Flight.StripLength, "454e5a");
        Pavement(-140, .08f, 64, 2530, "70797b");
        for (int i = 0; i < 9; i++)
            Box(world, new(-101, .04f, 960 - i * 279), new(142, .04f, 34), "70797b");
        for (int z = -1500; z < 1140; z += 45)
            Box(world, new(0, .076f, z), new(1, .02f, 21), "fff9da");
        foreach (int s in new[] { 1, -1 })
        {
            Box(world, new(s * 28, .075f, -200), new(.46f, .02f, 2700), "fffdf0");
            for (int j = 0; j < 6; j++)
                Box(world, new(s * (4 + j * 3.9f), .079f, 1103), new(2, .02f, 51), "fffef9");
            for (int j = 0; j < 60; j++)
            {
                var z = 1135 - j * 45;
                Box(world, new(s * 31, .36f, z), new(.48f, .7f, .48f), j < 4 ? "ff7335" : "f8fcc2");
            }
            for (int j = 0; j < 4; j++)
                Box(world, new(s * 12, .08f, 800 - j * 140), new(j == 0 ? 6 : 2, .02f, 38), "ffffff");
        }
        for (int i = 0; i < 12; i++)
        {
            int z = 900 - i * 169;
            Box(world, new(-217, 10, z), new(66, 20, 95), "ccd0c6");
            Box(world, new(-217, 21, z), new(70, 3, 97), i % 3 == 0 ? "ce6146" : "58758a");
            Box(world, new(-183, 8, z), new(3, 16, 78), "536572");
        }
        Round(world, new(-115, 22, 530), 5, 8, 44, "d7e1dd");
        Round(world, new(-115, 44, 530), 14, 8, 7, "26485c");
        Round(world, new(-115, 48, 530), 15, 15, 2, "fb7529");
        Round(world, new(-115, 55, 530), .4f, .4f, 15, "ffffff");
        var rng = new Random(214);
        for (int i = 0; i < 25; i++)
        {
            float cx = rng.Next(-5200, 5200), cz = rng.Next(-8000, -2700), cy = rng.Next(600, 1400);
            for (int j = 0; j < 4; j++)
            {
                var puff = Add(scene, new SphereMesh { RadialSegments = 9, Rings = 5 },
                    new(cx + j * 215, cy, cz + rng.Next(-80, 80)), "f9f9f8");
                puff.Scale = new(790, rng.Next(80, 220), 420);
                puff.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
        }
        for (int i = 0; i < 105; i++)
        {
            float x = rng.Next(-4800, -1450), z = rng.Next(-6600, 3800), h = rng.Next(150, 850);
            Round(scene, new(x, -40, z), 5, rng.Next(1050, 2550), h * 2, i % 2 == 0 ? "537e77" : "406772", 7);
        }
        for (int i = 0; i < 360; i++)
        {
            float x = rng.Next(-860, 430), z = rng.Next(-2500, 2200);
            if (x is > -275 and < 80) continue;
            Round(world, new(x, 4, z), .05f, rng.Next(2, 6), rng.Next(9, 21), i % 2 > 0 ? "306755" : "43784e", 6);
        }
        for (int i = 0; i < 230; i++)
            Box(world, new(rng.Next(510, 4400), -1.47f, rng.Next(-4300, 2300)), new(rng.Next(6, 60), .16f, 2), "43859c");
        Box(ship, new(0, -10, 0), new(38, 17, 282), "384d59");
        Box(ship, new(0, -15, 0), new(38.4f, 1.25f, 282.3f), "9c4838");
        Box(ship, new(0, -4, 141), new(24, 3.3f, .5f), "233445");
        for (int i = -8; i <= 8; i++)
            Box(ship, new(i * 2, -.85f, 148), new(1.2f, .45f, .2f), "ffbe5c");
        Box(ship, new(0, -.8f, 0), new(Flight.DeckWidth, 1.6f, Flight.DeckLength), "566274");
        for (int k = -1; k <= 1; k += 2)
        {
            Box(ship, new(k * 15, .04f, 0), new(.55f, .09f, 295), "fff1d5");
            Box(ship, new(k * 18, .04f, 0), new(.47f, .09f, 295), "ed8f37");
        }
        for (int i = -13; i < 14; i++)
            Box(ship, new(0, .04f, i * 11), new(.6f, .1f, 7), "ffe08a");
        for (int i = 0; i < 4; i++)
            Box(ship, new(0, .14f, 38 + i * 20), new(30, .13f, .41f), "141e29");
        Box(ship, new(24, -3, 0), new(15, 5, 76), "44566b");
        Box(ship, new(25, 7, 0), new(11, 17, 34), "92a3aa");
        Box(ship, new(25, 17, 0), new(14, 4, 37), "223e51");
        Box(ship, new(25, 19.5f, 0), new(15, 1, 38), "b5bdc3");
        for (int i = -2; i <= 2; i++)
            Box(ship, new(25 + i * 2.5f, 17, 18.55f), new(.3f, 4, .2f), "aabaad");
        for (int i = 0; i < 6; i++)
            Box(ship, new(25, 3 + i * 1.7f, 17.1f), new(7, .6f, .3f), "566376");
        Box(ship, new(25, 28, -2), new(13, 1.1f, 2), "607585");
        Round(ship, new(25, 26, 0), .6f, 2, 16, "c1c9cf");
        return world;
    }
}

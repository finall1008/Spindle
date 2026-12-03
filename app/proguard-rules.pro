-keepclassmembers @kotlinx.serialization.Serializable class top.finall.spindle.** {
    *** Companion;
    kotlinx.serialization.KSerializer serializer(...);
}
-keep,includedescriptorclasses class top.finall.spindle.**$$serializer { *; }

# WorkManager 2.10 的 Room 数据库通过反射实例化，R8 会删掉无参构造
-keep class * extends androidx.room.RoomDatabase { <init>(); }

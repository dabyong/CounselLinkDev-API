DECLARE @result int;
EXEC @result=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',@LockMode='Exclusive',
    @LockOwner='Transaction',@DbPrincipal='public',@LockTimeout=8000;
IF @result<0 THROW 56539,'Direct transfer migration scope lock unavailable.',1;
